using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Navifox.Core.Models;
using Navifox.Dialects.Firestore;
using Xunit;

namespace Navifox.Tests;

/// <summary>Simula l'API REST del Realtime Database su un albero JSON in memoria (GET con shallow/orderBy $key/limit, PATCH multi-percorso).</summary>
internal sealed class FakeRealtimeDatabase : HttpMessageHandler
{
    public JsonObject Root { get; } = new();
    public List<string> Requests { get; } = [];
    public string? LastAuthorization { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add($"{request.Method} {uri.PathAndQuery}");
        LastAuthorization = request.Headers.Authorization?.ToString();
        var path = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        path = path.EndsWith(".json", StringComparison.Ordinal) ? path[..^5] : path;
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : string.Empty));

        if (request.Method == HttpMethod.Patch)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            foreach (var (key, value) in body) Set(key, value?.DeepClone());
            return Json(body.ToJsonString());
        }

        var node = Find(path);
        if (node is JsonObject children)
        {
            IEnumerable<KeyValuePair<string, JsonNode?>> items = children.OrderBy(p => p.Key, RealtimeDatabaseStore.KeyComparer.Instance);
            if (query.TryGetValue("limitToFirst", out var first)) items = items.Take(int.Parse(first));
            if (query.TryGetValue("limitToLast", out var last)) items = items.TakeLast(int.Parse(last));
            var shallow = query.ContainsKey("shallow");
            var result = new JsonObject(items.Select(p => KeyValuePair.Create(p.Key, shallow ? (p.Value is JsonObject ? JsonValue.Create(true) : p.Value?.DeepClone()) : p.Value?.DeepClone())));
            return Json(result.ToJsonString());
        }
        return Json(node?.ToJsonString() ?? "null");
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private JsonNode? Find(string path)
    {
        JsonNode? node = Root;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) node = (node as JsonObject)?[part];
        return node;
    }

    private void Set(string path, JsonNode? value)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var target = Root;
        foreach (var part in parts[..^1])
        {
            if (target[part] is not JsonObject next) target[part] = next = new JsonObject();
            target = next;
        }
        if (value is null) target.Remove(parts[^1]);
        else target[parts[^1]] = value;
    }
}

public sealed class RealtimeDatabaseTests
{
    private readonly FakeRealtimeDatabase _server = new();
    private readonly RealtimeDatabaseStore _store;
    private readonly RealtimeDatabaseDialectProvider _provider;

    public RealtimeDatabaseTests()
    {
        _server.Root["vinili"] = JsonNode.Parse("""
            {
              "-Nb1": { "titolo": "Kind of Blue", "artista": "Miles Davis", "anno": 1959, "prezzo": 25.5, "disponibile": true, "tracce": ["So What", "Freddie Freeloader"] },
              "-Nb2": { "titolo": "Abbey Road", "artista": "The Beatles", "anno": 1969, "prezzo": 30, "disponibile": false },
              "-Nb3": { "titolo": "Blue Train", "artista": "John Coltrane", "anno": 1957, "info": { "etichetta": "Blue Note" } }
            }
            """);
        _server.Root["impostazioni"] = JsonNode.Parse("""{ "tema": "scuro", "versione": 3 }""");
        _server.Root["contatore"] = 42;
        _store = new RealtimeDatabaseStore(new Uri("https://vinile-3e2cf-default-rtdb.europe-west1.firebasedatabase.app"), null, new HttpClient(_server), _ => Task.FromResult<string?>("token-di-prova"));
        _provider = new RealtimeDatabaseDialectProvider((_, _) => Task.FromResult<IFirestoreStore>(_store));
    }

    private static ConnectionProfile Profile(bool readOnly = false) =>
        new() { Name = "rtdb", Kind = DatabaseKind.RealtimeDatabase, Host = "https://vinile-3e2cf-default-rtdb.europe-west1.firebasedatabase.app", ReadOnly = readOnly };

    private async Task<FirestoreConnection> Connect(bool readOnly = false) => (FirestoreConnection)await _provider.ConnectAsync(Profile(readOnly), CancellationToken.None);

    [Fact]
    public async Task ListsNodesAndInfersFields()
    {
        await using var connection = await Connect();
        Assert.Equal(DatabaseKind.RealtimeDatabase, _provider.Kind);
        Assert.Equal("vinile-3e2cf-default-rtdb", _store.DatabaseId);
        var tables = await _provider.ListTablesAsync(connection, _store.DatabaseId, _store.DatabaseId, CancellationToken.None);
        Assert.Equal(["contatore", "impostazioni", "vinili"], tables.Select(t => t.Name));
        Assert.Contains(_server.Requests, r => r.Contains("shallow=true"));
        var columns = await _provider.GetColumnsAsync(connection, "", "", "vinili", CancellationToken.None);
        Assert.Equal("__id", columns[0].Name);
        Assert.Equal("integer", columns.Single(c => c.Name == "anno").DataType);
        Assert.Equal("array", columns.Single(c => c.Name == "tracce").DataType);
        Assert.Equal("Bearer token-di-prova", _server.LastAuthorization);
    }

    [Fact]
    public async Task PagesByKeyOnServerAndFiltersOnClient()
    {
        await using var connection = await Connect();
        var page = await _provider.QueryPagedAsync(connection, "", "vinili", 0, 2, CancellationToken.None);
        Assert.Equal(["-Nb1", "-Nb2"], page.Rows.Select(r => (string)r[0]!));
        Assert.True(page.HasMore);
        Assert.Contains(_server.Requests, r => r.Contains("limitToFirst=3") && r.Contains("orderBy=%22%24key%22"));

        var filtered = await _provider.ExecuteAsync(connection, "SELECT titolo FROM vinili WHERE anno < 1960 ORDER BY anno", 100, CancellationToken.None);
        Assert.Equal(["Blue Train", "Kind of Blue"], filtered.Rows.Select(r => (string)r[0]!));
        Assert.Equal(2, await _provider.CountRowsAsync(connection, "", "vinili", "`artista` LIKE 'J%' OR `anno` = '1959'", CancellationToken.None));
        Assert.Equal(3, await _provider.CountRowsAsync(connection, "", "vinili", null, CancellationToken.None));
        var nested = await _provider.ExecuteAsync(connection, "SELECT __id FROM vinili WHERE info.etichetta = 'Blue Note'", 100, CancellationToken.None);
        Assert.Equal("-Nb3", nested.Rows.Single()[0]);
    }

    [Fact]
    public async Task GridSaveBecomesOneMultiPathUpdate()
    {
        await using var connection = await Connect();
        await _provider.GetColumnsAsync(connection, "", "", "vinili", CancellationToken.None);
        await _provider.ExecuteAsync(connection, "BEGIN", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "UPDATE `db`.`vinili` SET `prezzo` = '27.9', `tracce` = '[\"So What\"]' WHERE `__id` = '-Nb1'", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "INSERT INTO `db`.`vinili` (`__id`, `titolo`, `anno`) VALUES ('-Nb4', 'Thriller', '1982')", 0, CancellationToken.None);
        await _provider.ExecuteAsync(connection, "DELETE FROM `db`.`vinili` WHERE `__id` = '-Nb2'", 0, CancellationToken.None);
        Assert.DoesNotContain(_server.Requests, r => r.StartsWith("PATCH", StringComparison.Ordinal));
        await _provider.ExecuteAsync(connection, "COMMIT", 0, CancellationToken.None);

        Assert.Single(_server.Requests, r => r.StartsWith("PATCH", StringComparison.Ordinal));
        var vinili = _server.Root["vinili"]!.AsObject();
        Assert.Equal(27.9, vinili["-Nb1"]!["prezzo"]!.GetValue<double>());
        Assert.Single(vinili["-Nb1"]!["tracce"]!.AsArray());
        Assert.Equal("Miles Davis", vinili["-Nb1"]!["artista"]!.GetValue<string>());
        Assert.Equal(1982, vinili["-Nb4"]!["anno"]!.GetValue<long>());
        Assert.False(vinili.ContainsKey("-Nb2"));
    }

    [Fact]
    public async Task RejectsDuplicatesEmptyNodesAndReadOnlyWrites()
    {
        await using var connection = await Connect();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.ExecuteAsync(connection, "INSERT INTO vinili (__id, titolo) VALUES ('-Nb1', 'Doppio')", 0, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.ExecuteAsync(connection, "INSERT INTO vinili (__id) VALUES ('vuoto')", 0, CancellationToken.None));
        await using var readOnly = await Connect(readOnly: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.ExecuteAsync(readOnly, "DELETE FROM vinili WHERE anno > 0", 0, CancellationToken.None));
        Assert.Equal(3, _server.Root["vinili"]!.AsObject().Count);
    }

    [Fact]
    public async Task AutoKeysUpdatesWithoutIdAndPrimitiveChildren()
    {
        await using var connection = await Connect();
        await _provider.ExecuteAsync(connection, "INSERT INTO vinili (titolo) VALUES ('Nuovo'), ('Altro')", 0, CancellationToken.None);
        var keys = _server.Root["vinili"]!.AsObject().Select(p => p.Key).Where(k => !k.StartsWith("-Nb", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, keys.Length);
        Assert.All(keys, key => Assert.Equal(20, key.Length));

        var updated = await _provider.ExecuteAsync(connection, "UPDATE vinili SET in_offerta = TRUE WHERE anno >= 1959", 0, CancellationToken.None);
        Assert.Equal(2, updated.RecordsAffected);

        // Figli semplici (tema = 'scuro'): colonna __value, modificabile.
        var settings = await _provider.ExecuteAsync(connection, "SELECT * FROM impostazioni ORDER BY __id", 10, CancellationToken.None);
        Assert.Equal(["__id", "__value"], settings.Columns.Select(c => c.Name));
        await _provider.ExecuteAsync(connection, "UPDATE impostazioni SET __value = 'chiaro' WHERE __id = 'tema'", 0, CancellationToken.None);
        Assert.Equal("chiaro", _server.Root["impostazioni"]!["tema"]!.GetValue<string>());
    }

    [Fact]
    public void KeyOrderAndMultiPathMergeFollowFirebaseRules()
    {
        var keys = new[] { "b", "10", "2", "-a", "a" }.Order(RealtimeDatabaseStore.KeyComparer.Instance);
        Assert.Equal(["2", "10", "-a", "a", "b"], keys);

        var updates = new Dictionary<string, JsonNode?>();
        RealtimeDatabaseStore.Put(updates, "vinili/x", new JsonObject { ["titolo"] = "A" });
        RealtimeDatabaseStore.Put(updates, "vinili/x/anno", 2000);
        RealtimeDatabaseStore.Put(updates, "vinili/y/prezzo", 5);
        RealtimeDatabaseStore.Put(updates, "vinili/y", null);
        Assert.Equal(2, updates.Count);
        Assert.Equal(2000, updates["vinili/x"]!["anno"]!.GetValue<int>());
        Assert.Null(updates["vinili/y"]);
    }

    [Fact]
    public void NormalizesUrls()
    {
        Assert.Equal("https://abc-default-rtdb.firebaseio.com/", RealtimeDatabaseStore.NormalizeUrl("abc-default-rtdb.firebaseio.com").ToString());
        Assert.Throws<InvalidOperationException>(() => RealtimeDatabaseStore.NormalizeUrl("ftp://x"));
        Assert.True(DatabaseKind.RealtimeDatabase.IsDocumentStore());
        Assert.Equal("db", DatabaseKind.RealtimeDatabase.DefaultSchema("db"));
    }
}
