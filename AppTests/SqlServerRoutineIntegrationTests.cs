using Navifox.App.Services;
using Navifox.Core;
using Navifox.Core.Models;
using Navifox.Dialects;
using Xunit;
using Xunit.Abstractions;

namespace Navifox.AppTests;

/// <summary>
/// Stored procedure su un SQL Server vero. Si attiva con NAVIFOX_IT_MSSQL = stringa di connessione (es. LocalDB):
/// lavora su un database temporaneo «navifox_selftest_…» che poi elimina.
/// </summary>
public sealed class SqlServerRoutineIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ProcedureSaveKeepsGrantsAndExecutionReturnsEverything()
    {
        if (Environment.GetEnvironmentVariable("NAVIFOX_IT_MSSQL") is not { Length: > 0 } connectionString)
        {
            output.WriteLine("NAVIFOX_IT_MSSQL non impostata: test saltato.");
            return;
        }
        var access = new DatabaseAccessService([new SqlServerDialectProvider()]);
        var database = "navifox_selftest_" + Guid.NewGuid().ToString("N")[..8];
        var server = new ConnectionProfile { Name = "test", Kind = DatabaseKind.SqlServer, ConnectionStringOverride = connectionString };
        var profile = server with { ConnectionStringOverride = connectionString + ";Initial Catalog=" + database };
        var none = CancellationToken.None;
        async Task<StatementResult[]> Run(string sql) => [.. await access.ExecuteBatchAsync(profile, null, sql, 100, none)];
        async Task<StatementResult[]> Ok(string sql)
        {
            var results = await Run(sql);
            Assert.All(results, r => Assert.True(r.Error is null, r.Error?.Message));
            return results;
        }
        async Task<DatabaseObjectInfo?> Find(string name) =>
            (await access.ListSchemaObjectsAsync(profile, null!, "dbo", SchemaObjectKind.Routine, none)).FirstOrDefault(r => r.ObjectName == name);
        async Task Save(DatabaseObjectInfo? item, string? before, string after) =>
            await access.ExecuteSavePlanAsync(profile, null, SchemaObjectSql.BuildSave(DatabaseKind.SqlServer, "dbo", SchemaObjectKind.Routine, item, before, after), none);
        async Task<object?> Scalar(string sql) => (await Ok(sql))[0].Result!.Rows[0][0];

        Assert.Null((await access.ExecuteBatchAsync(server, null, $"CREATE DATABASE [{database}]", 0, none))[0].Error);
        try
        {
            await Ok("CREATE TYPE dbo.Ids AS TABLE (id INT); CREATE ROLE lettori;");
            await Save(null, null, """
                CREATE PROCEDURE [dbo].[usp_prova]
                  @nome NVARCHAR(50), @prezzo DECIMAL(10,2), @righe dbo.Ids READONLY, @totale INT OUTPUT
                AS
                BEGIN
                  SET NOCOUNT ON;
                  PRINT 'inizio';
                  SELECT 1 AS a UNION ALL SELECT 2;
                  SELECT 'x' AS b;
                  SET @totale = 42;
                END
                """);
            await Ok("GRANT EXECUTE ON dbo.usp_prova TO lettori");
            var item = (await Find("usp_prova"))!;
            var parameters = await access.GetRoutineParametersAsync(profile, null!, "dbo", item, none);
            Assert.Equal(["@nome NVARCHAR(50)", "@prezzo DECIMAL(10,2)", "@righe [dbo].[Ids] READONLY", "@totale INT OUTPUT"], parameters);

            // «Esegui»: due SELECT della procedura più il valore di OUTPUT, e il messaggio di PRINT.
            var result = Assert.Single(await Ok(SchemaObjectSql.RunTemplate(DatabaseKind.SqlServer, "dbo", item, parameters))).Result!;
            Assert.Equal(2, result.Rows.Count);
            Assert.Equal(["b", "totale"], result.More.Select(set => set.Columns[0].Name));
            Assert.Equal(42, result.More[1].Rows[0][0]);
            Assert.Equal(["inizio"], result.Messages);

            // Modifica: la GRANT resta.
            const string grants = "SELECT COUNT(*) FROM sys.database_permissions WHERE major_id = OBJECT_ID('dbo.usp_prova')";
            var before = await access.GetSchemaObjectDefinitionAsync(profile, null!, "dbo", SchemaObjectKind.Routine, item, none);
            await Save(item, before, before.Replace("42", "43"));
            Assert.Equal(1, await Scalar(grants));
            Assert.Contains("43", await access.GetSchemaObjectDefinitionAsync(profile, null!, "dbo", SchemaObjectKind.Routine, item, none));

            // Errore di sintassi: la versione precedente resta intatta.
            await Assert.ThrowsAnyAsync<Exception>(() => Save(item, before, "CREATE PROCEDURE dbo.usp_prova AS SELEC 1 FROM"));
            Assert.Equal(1, await Scalar(grants));

            // Nome nuovo: la vecchia resta.
            await Save(item, before, before.Replace("usp_prova", "usp_altra"));
            Assert.NotNull(await Find("usp_prova"));
            Assert.NotNull(await Find("usp_altra"));

            // Dopo sp_rename la definizione riporta il nome vecchio: si modifica comunque l'oggetto giusto.
            await Ok("EXEC sp_rename 'dbo.usp_altra', 'usp_rinominata'");
            var renamed = (await Find("usp_rinominata"))!;
            var stale = await access.GetSchemaObjectDefinitionAsync(profile, null!, "dbo", SchemaObjectKind.Routine, renamed, none);
            await Save(renamed, stale, stale.Replace("42", "44"));
            Assert.Null(await Find("usp_altra"));
            Assert.Contains("44", await access.GetSchemaObjectDefinitionAsync(profile, null!, "dbo", SchemaObjectKind.Routine, renamed, none));

            // Funzione scalare che diventa tabellare.
            const string scalar = "CREATE FUNCTION dbo.f() RETURNS INT AS BEGIN RETURN 1 END";
            await Save(null, null, scalar);
            await Save(await Find("f"), scalar, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT 7 AS n");
            Assert.Equal(7, await Scalar("SELECT n FROM dbo.f()"));

            // Un errore dopo PRINT porta con sé i messaggi; un errore dopo un risultato troncato non passa inosservato.
            var failed = Assert.Single(await Run("DECLARE @x INT = 1; PRINT 'prima'; THROW 50001, 'errore voluto', 1;"));
            Assert.Equal("errore voluto", failed.Error!.Message);
            Assert.Equal(["prima"], (IReadOnlyList<string>)failed.Error.Data[QueryResult.MessagesKey]!);
            var truncated = await access.ExecuteBatchAsync(profile, null, "DECLARE @x INT; SELECT name FROM sys.objects; THROW 50001, 'dopo', 1;", 1, none);
            Assert.Equal("dopo", truncated[0].Error?.Message);
        }
        finally
        {
            new SqlServerDialectProvider().ClearPools();
            await access.ExecuteBatchAsync(server, null, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]", 0, none);
        }
    }
}
