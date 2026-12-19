using Navifox.Core.Models;
using Navifox.Dialects.Firestore;
using Xunit;

namespace Navifox.Tests;

public sealed class FirestoreSqlTests
{
    [Fact]
    public void ParsesSelectWithFiltersOrderAndPaging()
    {
        var select = Assert.IsType<FirestoreSelect>(FirestoreSql.Parse(
            "SELECT nome, indirizzo.citta FROM `(default)`.`clienti` WHERE eta >= 18 AND (citta = 'Roma' OR citta IN ('Milano', 'Torino')) ORDER BY eta DESC, nome LIMIT 10 OFFSET 20"));
        Assert.Equal(["nome"], select.Columns![0]);
        Assert.Equal(["indirizzo", "citta"], select.Columns[1]);
        Assert.Equal("clienti", select.Query.Collection);
        Assert.Equal(10, select.Query.Limit);
        Assert.Equal(20, select.Query.Offset);
        var and = Assert.IsType<FirestoreAnd>(select.Query.Where);
        var age = Assert.IsType<FirestoreComparison>(and.Conditions[0]);
        Assert.Equal(">=", age.Operator);
        Assert.Equal(18L, age.Value);
        Assert.IsType<FirestoreOr>(and.Conditions[1]);
        Assert.True(select.Query.Orders[0].Descending);
    }

    [Fact]
    public void ParsesCountDistinctAndLimitForms()
    {
        Assert.True(Assert.IsType<FirestoreSelect>(FirestoreSql.Parse("SELECT COUNT(*) FROM ordini WHERE stato = 'aperto'")).CountOnly);
        Assert.True(Assert.IsType<FirestoreSelect>(FirestoreSql.Parse("SELECT DISTINCT citta FROM clienti")).Distinct);
        Assert.Equal(5, Assert.IsType<FirestoreSelect>(FirestoreSql.Parse("SELECT TOP 5 * FROM clienti")).Query.Limit);
        var mysql = Assert.IsType<FirestoreSelect>(FirestoreSql.Parse("SELECT * FROM clienti LIMIT 40, 20"));
        Assert.Equal((20, 40), (mysql.Query.Limit, mysql.Query.Offset));
    }

    [Fact]
    public void TranslatesLikePrefixIntoRange()
    {
        var select = Assert.IsType<FirestoreSelect>(FirestoreSql.Parse("SELECT * FROM clienti WHERE nome LIKE 'Ros%'"));
        var range = Assert.IsType<FirestoreAnd>(select.Query.Where);
        Assert.Equal(">=", ((FirestoreComparison)range.Conditions[0]).Operator);
        Assert.Equal("Ros", ((FirestoreComparison)range.Conditions[0]).Value);
        Assert.Throws<FormatException>(() => FirestoreSql.Parse("SELECT * FROM clienti WHERE nome LIKE '%ossi%'"));
    }

    [Fact]
    public void ParsesWritesAndTypedLiterals()
    {
        var insert = Assert.IsType<FirestoreInsert>(FirestoreSql.Parse(
            "INSERT INTO luoghi (__id, nome, pos, creato, attivo, tag) VALUES ('roma', 'Roma', GEOPOINT(41.9, 12.5), TIMESTAMP '2024-05-01T10:00:00Z', TRUE, JSON '[\"a\",\"b\"]')"));
        Assert.Equal("luoghi", insert.Collection);
        var row = insert.Rows[0];
        Assert.Equal(new FirestoreGeoPoint(41.9, 12.5), row[2]);
        Assert.Equal(new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc), row[3]);
        Assert.Equal(true, row[4]);
        Assert.Equal(2, Assert.IsAssignableFrom<IReadOnlyList<object?>>(row[5]).Count);
        Assert.True(Assert.IsType<FirestoreInsert>(FirestoreSql.Parse("REPLACE INTO luoghi (__id) VALUES ('x')")).Replace);

        var update = Assert.IsType<FirestoreUpdate>(FirestoreSql.Parse("UPDATE clienti SET indirizzo.citta = 'Napoli', eta = 31 WHERE __id = 'c1'"));
        Assert.Equal(["indirizzo", "citta"], update.Assignments[0].Key);
        Assert.True(((FirestoreComparison)update.Where).IsDocumentId);
        Assert.Throws<FormatException>(() => FirestoreSql.Parse("UPDATE clienti SET eta = 1"));
        Assert.Throws<FormatException>(() => FirestoreSql.Parse("DELETE FROM clienti"));
        Assert.Throws<FormatException>(() => FirestoreSql.Parse("UPDATE clienti SET __id = 'x' WHERE __id = 'y'"));
    }

    [Fact]
    public void SplitsScriptsAndRoundTripsLiterals()
    {
        var parts = FirestoreSql.Split("-- commento\nSELECT * FROM a WHERE x = 'uno;due';\nDELETE FROM a WHERE __id = 'z';").ToArray();
        Assert.Equal(2, parts.Length);
        Assert.Contains("'uno;due'", parts[0]);
        foreach (var value in new object?[] { null, "l'apostrofo", 42L, 1.5, true, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), new FirestoreGeoPoint(1, 2), new FirestoreReference("clienti/c1") })
        {
            var insert = Assert.IsType<FirestoreInsert>(FirestoreSql.Parse($"INSERT INTO t (v) VALUES ({FirestoreSql.FormatLiteral(value)})"));
            Assert.Equal(value, insert.Rows[0][0]);
        }
    }

    [Fact]
    public void ReportsPositionOnErrors()
    {
        var error = Assert.Throws<FormatException>(() => FirestoreSql.Parse("SELECT * FROM clienti c JOIN ordini o ON c.id = o.cliente"));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }
}

public sealed class FirestoreProviderTests
{
    private readonly InMemoryFirestoreStore _store = new();
    private readonly FirestoreDialectProvider _provider;

    public FirestoreProviderTests()
    {
        _provider = new FirestoreDialectProvider((_, _) => Task.FromResult<IFirestoreStore>(_store));
        _store.Seed("clienti", "c1", new Dictionary<string, object?> { ["nome"] = "Rossi", ["eta"] = 40L, ["indirizzo"] = new Dictionary<string, object?> { ["citta"] = "Roma" } });
        _store.Seed("clienti", "c2", new Dictionary<string, object?> { ["nome"] = "Bianchi", ["eta"] = 25L, ["attivo"] = true });
        _store.Seed("clienti", "c3", new Dictionary<string, object?> { ["nome"] = "Verdi", ["eta"] = 33L });
        _store.Seed("ordini", "o1", new Dictionary<string, object?> { ["totale"] = 10.5 });
    }

    private static ConnectionProfile Profile(bool readOnly = false) => new() { Name = "fs", Kind = DatabaseKind.Firestore, Host = "demo-progetto", ReadOnly = readOnly };

    private async Task<FirestoreConnection> Connect(bool readOnly = false) =>
        (FirestoreConnection)await _provider.ConnectAsync(Profile(readOnly), CancellationToken.None);

    [Fact]
    public async Task ListsCollectionsAndInfersColumns()
    {
        await using var connection = await Connect();
        var tables = await _provider.ListTablesAsync(connection, "(default)", "(default)", CancellationToken.None);
        Assert.Equal(["clienti", "ordini"], tables.Select(t => t.Name).OrderBy(n => n));
        var columns = await _provider.GetColumnsAsync(connection, "(default)", "(default)", "clienti", CancellationToken.None);
        Assert.Equal("__id", columns[0].Name);
        Assert.True(columns[0].IsPrimaryKey);
        Assert.Equal("integer", columns.Single(c => c.Name == "eta").DataType);
        Assert.Equal("map", columns.Single(c => c.Name == "indirizzo").DataType);
        Assert.Contains(columns, c => c.Name == "attivo");
    }

    [Fact]
    public async Task PagesCountsAndFiltersWithTextValues()
    {
        await using var connection = await Connect();
        await _provider.GetColumnsAsync(connection, "(default)", "(default)", "clienti", CancellationToken.None);
        var page = await _provider.QueryPagedAsync(connection, "(default)", "clienti", 0, 2, CancellationToken.None, orderBy: "`eta` DESC");
        Assert.Equal(2, page.Rows.Count);
        Assert.True(page.HasMore);
        Assert.Equal("c1", page.Rows[0][0]);
        Assert.Contains("Roma", (string)page.Rows[0][page.Columns.ToList().FindIndex(c => c.Name == "indirizzo")]!);
        // Il filtro della griglia scrive '33' come testo: va confrontato come numero.
        Assert.Equal(1, await _provider.CountRowsAsync(connection, "(default)", "clienti", "`eta` = '33'", CancellationToken.None));
        Assert.Equal(3, await _provider.CountRowsAsync(connection, "(default)", "clienti", null, CancellationToken.None));
    }

    [Fact]
    public async Task GridSaveIsAtomicWithBeginCommit()
    {
        await using var connection = await Connect();
        await _provider.GetColumnsAsync(connection, "(default)", "(default)", "clienti", CancellationToken.None);
        await _provider.ExecuteAsync(connection, "BEGIN", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "UPDATE `(default)`.`clienti` SET `eta` = '41' WHERE `__id` = 'c1'", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "INSERT INTO `(default)`.`clienti` (`__id`, `nome`) VALUES ('c4', 'Neri')", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "DELETE FROM `(default)`.`clienti` WHERE `__id` = 'c2'", 0, CancellationToken.None);
        Assert.NotNull(await _store.GetAsync("clienti", "c2", CancellationToken.None));
        await _provider.ExecuteAsync(connection, "COMMIT", 0, CancellationToken.None);

        Assert.Equal(41L, (await _store.GetAsync("clienti", "c1", CancellationToken.None))!.Fields["eta"]);
        Assert.NotNull(await _store.GetAsync("clienti", "c4", CancellationToken.None));
        Assert.Null(await _store.GetAsync("clienti", "c2", CancellationToken.None));
    }

    [Fact]
    public async Task RollbackDiscardsAndFailedCommitChangesNothing()
    {
        await using var connection = await Connect();
        await _provider.ExecuteAsync(connection, "BEGIN", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "DELETE FROM clienti WHERE __id = 'c1'", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "ROLLBACK", 0, CancellationToken.None);
        Assert.NotNull(await _store.GetAsync("clienti", "c1", CancellationToken.None));

        await _provider.ExecuteAsync(connection, "BEGIN", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "DELETE FROM clienti WHERE __id = 'c1'", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "INSERT INTO clienti (__id, nome) VALUES ('c2', 'Doppione')", 0, CancellationToken.None);
        await Assert.ThrowsAnyAsync<Exception>(() => _provider.ExecuteAsync(connection, "COMMIT", 0, CancellationToken.None));
        Assert.NotNull(await _store.GetAsync("clienti", "c1", CancellationToken.None));
        Assert.Equal("Bianchi", (await _store.GetAsync("clienti", "c2", CancellationToken.None))!.Fields["nome"]);
    }

    [Fact]
    public async Task ReadOnlyConnectionRejectsWrites()
    {
        await using var connection = await Connect(readOnly: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.ExecuteAsync(connection, "DELETE FROM clienti WHERE eta > 0", 0, CancellationToken.None));
        Assert.Equal(3, (await _provider.ExecuteAsync(connection, "SELECT * FROM clienti", 100, CancellationToken.None)).Rows.Count);
    }

    [Fact]
    public async Task QueryEditorStatementsWork()
    {
        await using var connection = await Connect();
        var result = await _provider.ExecuteAsync(connection, "SELECT nome FROM clienti WHERE eta > 30 ORDER BY eta", 100, CancellationToken.None);
        Assert.Equal(["Verdi", "Rossi"], result.Rows.Select(r => (string)r[0]!));
        var truncated = await _provider.ExecuteAsync(connection, "SELECT * FROM clienti", 2, CancellationToken.None);
        Assert.True(truncated.Truncated);
        var updated = await _provider.ExecuteAsync(connection, "UPDATE clienti SET segmento = 'senior' WHERE eta >= 33", 0, CancellationToken.None);
        Assert.Equal(2, updated.RecordsAffected);
        var count = await _provider.ExecuteAsync(connection, "SELECT COUNT(*) FROM clienti WHERE segmento = 'senior'", 0, CancellationToken.None);
        Assert.Equal(2L, count.Rows[0][0]);
        var collections = await _provider.ExecuteAsync(connection, "SHOW COLLECTIONS", 0, CancellationToken.None);
        Assert.Equal(2, collections.Rows.Count);
        await _provider.ExecuteAsync(connection, "INSERT INTO clienti (nome) VALUES ('Auto')", 0, CancellationToken.None);
        Assert.Equal(4, await _provider.CountRowsAsync(connection, "(default)", "clienti", null, CancellationToken.None));
    }

    [Fact]
    public async Task DumpScriptRestoresByReplacingDocuments()
    {
        await using var connection = await Connect();
        var columns = (await _provider.GetColumnsAsync(connection, "(default)", "(default)", "clienti", CancellationToken.None)).Select(c => c.Name).ToArray();
        var rows = new List<IReadOnlyList<object?>>();
        await foreach (var row in _provider.StreamRowsAsync(connection, "(default)", "clienti", CancellationToken.None)) rows.Add(row);
        var script = _provider.BuildInsert("(default)", "clienti", columns, rows);
        await _provider.ExecuteAsync(connection, "UPDATE clienti SET nome = 'Cambiato' WHERE __id = 'c1'", 0, CancellationToken.None);
        foreach (var statement in _provider.SplitScript(script)) await _provider.ExecuteAsync(connection, statement, 0, CancellationToken.None);
        var restored = await _store.GetAsync("clienti", "c1", CancellationToken.None);
        Assert.Equal("Rossi", restored!.Fields["nome"]);
        Assert.Equal("Roma", ((IReadOnlyDictionary<string, object?>)restored.Fields["indirizzo"]!)["citta"]);
        Assert.Equal(3, await _provider.CountRowsAsync(connection, "(default)", "clienti", null, CancellationToken.None));
    }

    [Fact]
    public void ProfileMapsEmulatorAndDefaults()
    {
        var profile = Profile() with { AdvancedParameters = "emulatorHost=localhost:8080" };
        Assert.Equal("localhost:8080", profile.FirestoreEmulatorHost);
        Assert.Equal("demo-progetto @ localhost:8080", profile.Endpoint);
        Assert.Equal("(default)", DatabaseKind.Firestore.DefaultSchema("(default)"));
        Assert.True(DatabaseKind.Firestore.IsDocumentStore());
    }

    [Fact]
    public void ExplainsMissingFirestoreDatabase()
    {
        var rpc = new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied,
            "Cloud Firestore API has not been used in project vinile-3e2cf before or it is disabled."));
        var explained = FirestoreDialectProvider.Explain(rpc, "vinile-3e2cf");
        Assert.Contains("Realtime Database", explained.Message);
        Assert.Contains("project=vinile-3e2cf", explained.Message);
    }
}
