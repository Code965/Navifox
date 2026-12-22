using Navifox.App.Services;
using Navifox.App.ViewModels;
using Navifox.Core;
using Navifox.Core.Models;
using Navifox.Dialects;
using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    [Fact]
    public async Task LaCopiaDiUnaTabellaPortaAncheIDatiConLeColonneCalcolate()
    {
        var profile = fixture.Profile("Copia tabella");
        await Execute(profile, "CREATE TABLE t(id INTEGER PRIMARY KEY AUTOINCREMENT, nome TEXT, maiuscolo TEXT GENERATED ALWAYS AS (upper(nome)) STORED)",
            "CREATE INDEX ix_t_nome ON t(nome)", "INSERT INTO t(id, nome) VALUES (5,'a'),(9,'b'),(12,NULL)");
        Assert.Equal(3, await MainWindowViewModel.CopyTableAsync(fixture.Access, profile, "main", "main", "t", "t_copy", withData: true));
        var copy = await Table(profile, "t_copy");
        Assert.Equal(3, copy.Rows.Count);
        Assert.Equal(0, await MainWindowViewModel.CopyTableAsync(fixture.Access, profile, "main", "main", "t", "t_vuota", withData: false));
        Assert.Empty((await Table(profile, "t_vuota")).Rows);
    }

    [Fact]
    public async Task SeLaCopiaFallisceUnaTabellaGiaEsistenteNonVieneToccata()
    {
        var profile = fixture.Profile("Copia su esistente");
        await Execute(profile, "CREATE TABLE t(id INTEGER PRIMARY KEY)", "CREATE TABLE t_copy(id INTEGER PRIMARY KEY)", "INSERT INTO t_copy VALUES (1)");
        await Assert.ThrowsAnyAsync<Exception>(() => MainWindowViewModel.CopyTableAsync(fixture.Access, profile, "main", "main", "t", "t_copy", withData: true));
        Assert.Single((await Table(profile, "t_copy")).Rows);
    }

    /// <summary>Opt-in (NAVIFOX_COPY_IT=1): server locali, database temporaneo con nome casuale eliminato alla fine.</summary>
    [Theory]
    [InlineData(DatabaseKind.MySql)]
    [InlineData(DatabaseKind.PostgreSql)]
    [InlineData(DatabaseKind.SqlServer)]
    public async Task CopiaTabellaConDatiSuServerLocale(DatabaseKind kind)
    {
        if (Environment.GetEnvironmentVariable("NAVIFOX_COPY_IT") != "1") return;
        var saved = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Navifox", "connections.json");
        if (File.Exists(saved)) File.Copy(saved, Path.Combine(fixture.Root, "connections.json"), overwrite: true);
        var server = (await new ConnectionProfileStore().LoadAsync()).FirstOrDefault(p => p.Kind == kind && !p.ReadOnly && !p.UseSshTunnel
            && p.Host is ("localhost" or "127.0.0.1"));
        // SQL Server: LocalDB con autenticazione integrata.
        if (kind == DatabaseKind.SqlServer) server = new ConnectionProfile { Name = "LocalDB", Kind = kind, Host = @"(localdb)\MSSQLLocalDB", DefaultDatabase = "master" };
        Assert.NotNull(server);
        IDialectProvider provider = kind switch { DatabaseKind.MySql => new MySqlDialectProvider(), DatabaseKind.PostgreSql => new PostgreSqlDialectProvider(), _ => new SqlServerDialectProvider() };
        var access = new DatabaseAccessService([provider]);
        var database = "navifox_copy_it_" + Guid.NewGuid().ToString("N")[..12];
        var admin = server with { DefaultDatabase = provider.MaintenanceDatabase };
        async Task Run(ConnectionProfile p, string? db, string sql) => Assert.All(await access.ExecuteBatchAsync(p, db, sql, 0, CancellationToken.None), r => Assert.Null(r.Error));
        await Run(admin, provider.MaintenanceDatabase, provider.BuildCreateDatabaseSql(new(database)));
        try
        {
            var schema = kind switch { DatabaseKind.MySql => database, DatabaseKind.PostgreSql => "public", _ => "dbo" };
            await Run(server, database, kind switch
            {
                DatabaseKind.MySql => "CREATE TABLE t(id INT AUTO_INCREMENT PRIMARY KEY, nome VARCHAR(50), m VARCHAR(50) GENERATED ALWAYS AS (UPPER(nome)) STORED, KEY ix_nome(nome)); INSERT INTO t(id,nome) VALUES (5,'a'),(9,'b'),(12,NULL)",
                DatabaseKind.PostgreSql => "CREATE TABLE t(id INT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, nome TEXT, m TEXT GENERATED ALWAYS AS (upper(nome)) STORED); INSERT INTO t(id,nome) OVERRIDING SYSTEM VALUE VALUES (5,'a'),(9,'b'),(12,NULL)",
                _ => "CREATE TABLE dbo.t(id INT IDENTITY(1,1) PRIMARY KEY, nome NVARCHAR(50), m AS (UPPER(nome)), v ROWVERSION)\nGO\nSET IDENTITY_INSERT dbo.t ON\nGO\nINSERT INTO dbo.t(id,nome) VALUES (5,'a'),(9,'b'),(12,NULL)\nGO\nSET IDENTITY_INSERT dbo.t OFF",
            });
            Assert.Equal(3, await MainWindowViewModel.CopyTableAsync(access, server, database, schema, "t", "t_copy", withData: true));
            var tables = await access.ListTablesAsync(server, database, schema, CancellationToken.None);
            Assert.Equal(3, tables.Single(t => t.Name == "t_copy").EstimatedRows);
            await Run(server, database, $"INSERT INTO {(kind == DatabaseKind.SqlServer ? "dbo." : "")}t_copy(nome) VALUES ('nuovo')");
        }
        finally
        {
            provider.ClearPools();
            await Run(admin, provider.MaintenanceDatabase, provider.BuildDropDatabaseSql(database));
        }
    }
}
