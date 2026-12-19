using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Navifox.Core;
using Navifox.Core.Models;

namespace Navifox.Dialects.Firestore;

/// <summary>
/// Firestore come database di Navifox: le collezioni sono tabelle, i documenti righe (colonna <c>__id</c> = id del documento,
/// chiave primaria), i campi di primo livello colonne rilevate dai documenti. Le istruzioni passano da <see cref="FirestoreSql"/>.
/// BEGIN/COMMIT/ROLLBACK raccolgono le scritture in un batch atomico.
/// </summary>
public class FirestoreDialectProvider : IDialectProvider
{
    /// <summary>Documenti letti per rilevare i campi di una collezione.</summary>
    public const int SampleSize = 200;

    private static readonly ConcurrentDictionary<string, Task<IFirestoreStore>> Stores = new();
    // Tipi dei campi per collezione (progetto/database/collezione → campo → tipo), usati per riportare al tipo giusto i valori modificati.
    private static readonly ConcurrentDictionary<string, IReadOnlyList<ColumnInfo>> Schemas = new();

    private readonly Func<ConnectionProfile, CancellationToken, Task<IFirestoreStore>> _storeFactory;

    private readonly DatabaseKind _kind;
    // Nome del servizio nei messaggi e nelle proprietà («Firestore» o «Realtime Database»).
    private readonly string _label;
    private readonly string _container;

    public FirestoreDialectProvider() : this(null) { }

    /// <summary>Con <paramref name="storeFactory"/> si sostituisce l'accesso a Google (test, archivio in memoria).</summary>
    public FirestoreDialectProvider(Func<ConnectionProfile, CancellationToken, Task<IFirestoreStore>>? storeFactory)
        : this(DatabaseKind.Firestore, storeFactory) { }

    protected FirestoreDialectProvider(DatabaseKind kind, Func<ConnectionProfile, CancellationToken, Task<IFirestoreStore>>? storeFactory)
    {
        _kind = kind;
        var realtime = kind == DatabaseKind.RealtimeDatabase;
        _label = realtime ? "Realtime Database" : "Firestore";
        _container = realtime ? "Nodo" : "Collezione";
        _storeFactory = storeFactory ?? (realtime ? ConnectRealtimeAsync : ConnectGoogleAsync);
    }

    public DatabaseKind Kind => _kind;

    // ───────────────────────── Connessione ─────────────────────────

    public async Task<DbConnection> ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profile.Host))
            throw new InvalidOperationException(_kind == DatabaseKind.RealtimeDatabase
                ? "Indica l'URL del Realtime Database (console Firebase › Realtime Database, in cima ai dati)."
                : "Indica l'ID del progetto Firebase / Google Cloud.");
        var store = await _storeFactory(profile, cancellationToken).ConfigureAwait(false);
        var connection = new FirestoreConnection(store, profile.ReadOnly);
        ActivityRecording.Register(connection, profile);
        return connection;
    }

    private static string DatabaseOf(ConnectionProfile profile) =>
        string.IsNullOrWhiteSpace(profile.DefaultDatabase) ? "(default)" : profile.DefaultDatabase.Trim();

    /// <summary>Il client Google si crea una volta per progetto, database e chiave: ogni operazione di Navifox riusa lo stesso canale.</summary>
    private static async Task<IFirestoreStore> ConnectGoogleAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        var key = string.Join("|", profile.Host.Trim(), DatabaseOf(profile), profile.FirestoreEmulatorHost ?? string.Empty,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Password ?? string.Empty))));
        var task = Stores.GetOrAdd(key, _ => CreateGoogleAsync(profile));
        try { return await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception) when (task.IsFaulted || task.IsCanceled)
        {
            Stores.TryRemove(KeyValuePair.Create(key, task));
            throw;
        }
    }

    private static async Task<IFirestoreStore> ConnectRealtimeAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        var key = string.Join("|", "rtdb", profile.Host.Trim().TrimEnd('/'), profile.FirestoreEmulatorHost ?? string.Empty,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Password ?? string.Empty))));
        var task = Stores.GetOrAdd(key, _ => CreateRealtimeAsync(profile));
        try { return await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception) when (task.IsFaulted || task.IsCanceled)
        {
            Stores.TryRemove(KeyValuePair.Create(key, task));
            throw;
        }
    }

    private static async Task<IFirestoreStore> CreateRealtimeAsync(ConnectionProfile profile)
    {
        var json = string.IsNullOrWhiteSpace(profile.Password) ? null : profile.Password.Trim();
        if (json is not null && !json.StartsWith('{'))
            throw new InvalidOperationException("La chiave del service account deve essere il contenuto del file JSON scaricato dalla console Firebase (Impostazioni progetto › Account di servizio).");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await RealtimeDatabaseStore.ConnectAsync(profile.Host, json, profile.FirestoreEmulatorHost, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Errori di Google tradotti in indicazioni pratiche (API non attiva, permessi, indice mancante).</summary>
    public static Exception Explain(Exception error, string? projectId = null)
    {
        if (error is not Grpc.Core.RpcException rpc) return error;
        var detail = rpc.Status.Detail ?? string.Empty;
        var project = projectId ?? "del progetto";
        if (detail.Contains("has not been used", StringComparison.OrdinalIgnoreCase) || detail.Contains("is disabled", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("database (default) does not exist", StringComparison.OrdinalIgnoreCase) || rpc.StatusCode == Grpc.Core.StatusCode.NotFound && detail.Contains("database", StringComparison.OrdinalIgnoreCase))
            return new InvalidOperationException(
                $"Nel progetto «{project}» non c'è un database Firestore (o la Cloud Firestore API è disattivata). " +
                "Se l'app salva i dati nel Realtime Database, crea la connessione con il driver «Firebase Realtime Database». " +
                $"Per usare Firestore crealo dalla console Firebase › Firestore Database › Crea database, oppure attiva l'API: https://console.cloud.google.com/apis/library/firestore.googleapis.com?project={projectId}", rpc);
        if (rpc.StatusCode is Grpc.Core.StatusCode.PermissionDenied or Grpc.Core.StatusCode.Unauthenticated)
            return new InvalidOperationException("Accesso negato da Firestore: usa la chiave di un service account del progetto con un ruolo che può leggere il database (ad esempio «Cloud Datastore User» o «Firebase Admin»).", rpc);
        if (rpc.StatusCode == Grpc.Core.StatusCode.FailedPrecondition && detail.Contains("index", StringComparison.OrdinalIgnoreCase))
            return new InvalidOperationException($"Firestore chiede un indice composto per questa query. Crealo dal link indicato: {detail}", rpc);
        return new InvalidOperationException($"Firestore: {detail}", rpc);
    }

    private static async Task<IFirestoreStore> CreateGoogleAsync(ConnectionProfile profile)
    {
        var json = string.IsNullOrWhiteSpace(profile.Password) ? null : profile.Password.Trim();
        if (json is not null && !json.StartsWith('{'))
            throw new InvalidOperationException("La chiave del service account deve essere il contenuto del file JSON scaricato dalla console Firebase (Impostazioni progetto › Account di servizio).");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        IFirestoreStore store;
        try { store = await GoogleFirestoreStore.ConnectAsync(profile.Host.Trim(), DatabaseOf(profile), json, profile.FirestoreEmulatorHost, timeout.Token).ConfigureAwait(false); }
        catch (InvalidOperationException error) when (json is null && error.Message.Contains("credentials", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Nessuna credenziale Google trovata: carica la chiave JSON del service account nella connessione, oppure esegui «gcloud auth application-default login».", error);
        }
        // Verifica subito accesso e permessi con una lettura minima (una collezione che non esiste: costa al più una lettura).
        try { await foreach (var _ in store.QueryAsync(new FirestoreQuery("__navifox_verifica__", Limit: 1), timeout.Token).ConfigureAwait(false)) break; }
        catch (Grpc.Core.RpcException error) { throw Explain(error, profile.Host.Trim()); }
        return store;
    }

    private static FirestoreConnection Firestore(DbConnection connection) =>
        connection as FirestoreConnection ?? throw new InvalidOperationException("Connessione non Firebase.");

    private static string SchemaKey(IFirestoreStore store, string collection) => $"{store.ProjectId}|{store.DatabaseId}|{collection}";

    // ───────────────────────── Catalogo ─────────────────────────

    public Task<IReadOnlyList<string>> ListDatabasesAsync(DbConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([Firestore(connection).Store.DatabaseId]);

    public Task<IReadOnlyList<string>> ListSchemasAsync(DbConnection connection, string database, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([database]);

    public async Task<IReadOnlyList<DatabaseObjectInfo>> ListTablesAsync(DbConnection connection, string database, string schema, CancellationToken cancellationToken)
    {
        var names = await Firestore(connection).Store.ListCollectionsAsync(null, cancellationToken).ConfigureAwait(false);
        return names.Select(name => new DatabaseObjectInfo(name, "BASE TABLE", Comment: _container, Engine: _label)).ToArray();
    }

    public async Task<IReadOnlyList<ColumnInfo>> GetColumnsAsync(DbConnection connection, string database, string schema, string table, CancellationToken cancellationToken)
    {
        var store = Firestore(connection).Store;
        var sample = new List<FirestoreDocument>();
        await foreach (var document in store.QueryAsync(new FirestoreQuery(table, Limit: SampleSize), cancellationToken).ConfigureAwait(false)) sample.Add(document);
        return Remember(store, table, Infer(sample));
    }

    /// <summary>Colonne dai documenti: <c>__id</c> (chiave) e poi i campi nell'ordine in cui compaiono, con il tipo più frequente.</summary>
    public static IReadOnlyList<ColumnInfo> Infer(IEnumerable<FirestoreDocument> documents, IReadOnlyList<ColumnInfo>? known = null)
    {
        var order = new List<string>();
        var types = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var presence = new Dictionary<string, int>(StringComparer.Ordinal);
        var count = 0;
        foreach (var column in known ?? [])
            if (column.Name != FirestoreQuery.DocumentIdField && !types.ContainsKey(column.Name)) { order.Add(column.Name); types[column.Name] = new() { [column.DataType] = 0 }; presence[column.Name] = 0; }
        foreach (var document in documents)
        {
            count++;
            foreach (var (name, value) in document.Fields)
            {
                if (!types.TryGetValue(name, out var counts)) { order.Add(name); types[name] = counts = new(StringComparer.Ordinal); presence[name] = 0; }
                presence[name]++;
                var type = FirestoreValues.TypeName(value);
                if (type != "null") counts[type] = counts.GetValueOrDefault(type) + 1;
            }
        }
        var columns = new List<ColumnInfo> { new(FirestoreQuery.DocumentIdField, "id", false, IsPrimaryKey: true) };
        foreach (var name in order)
        {
            var counts = types[name];
            var type = counts.Count == 0 ? "null" : counts.MaxBy(p => p.Value).Key;
            // Mancante in qualche documento o con valori null: il campo è facoltativo.
            columns.Add(new ColumnInfo(name, type, IsNullable: true));
        }
        return columns;
    }

    private static IReadOnlyList<ColumnInfo> Remember(IFirestoreStore store, string collection, IReadOnlyList<ColumnInfo> columns)
    {
        Schemas[SchemaKey(store, collection)] = columns;
        return columns;
    }

    private static string? FieldType(IFirestoreStore store, string collection, IReadOnlyList<string> field) =>
        field.Count == 1 && Schemas.TryGetValue(SchemaKey(store, collection), out var columns)
            ? columns.FirstOrDefault(c => c.Name == field[0])?.DataType : null;

    // ───────────────────────── Dati ─────────────────────────

    public async Task<DataPage> QueryPagedAsync(DbConnection connection, string schema, string table, int pageIndex, int pageSize, CancellationToken cancellationToken, string? where = null, string? orderBy = null)
    {
        var sql = new StringBuilder($"SELECT * FROM {QuoteIdentifier(table)}");
        if (!string.IsNullOrWhiteSpace(where)) sql.Append(" WHERE ").Append(where);
        if (!string.IsNullOrWhiteSpace(orderBy)) sql.Append(" ORDER BY ").Append(orderBy);
        var select = (FirestoreSelect)Parse(sql.ToString());
        var store = Firestore(connection).Store;
        var documents = new List<FirestoreDocument>();
        var query = Coerced(store, select.Query) with { Limit = pageSize + 1, Offset = pageIndex * pageSize };
        await foreach (var document in store.QueryAsync(query, cancellationToken).ConfigureAwait(false)) documents.Add(document);
        var hasMore = documents.Count > pageSize;
        if (hasMore) documents.RemoveAt(documents.Count - 1);
        Schemas.TryGetValue(SchemaKey(store, table), out var known);
        var columns = Remember(store, table, Infer(documents, known));
        return new DataPage(columns, documents.Select(d => Row(d, columns)).ToArray(), pageIndex, pageSize, hasMore);
    }

    public async Task<long> CountRowsAsync(DbConnection connection, string schema, string table, string? where, CancellationToken cancellationToken)
    {
        var sql = $"SELECT COUNT(*) FROM {QuoteIdentifier(table)}" + (string.IsNullOrWhiteSpace(where) ? string.Empty : " WHERE " + where);
        var select = (FirestoreSelect)Parse(sql);
        var store = Firestore(connection).Store;
        return await store.CountAsync(Coerced(store, select.Query), cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<object?> Row(FirestoreDocument document, IReadOnlyList<ColumnInfo> columns) =>
        columns.Select(c => c.Name == FirestoreQuery.DocumentIdField ? document.Id : FirestoreValues.ForDisplay(document.Fields.GetValueOrDefault(c.Name))).ToArray();

    private static FirestoreStatement Parse(string sql)
    {
        try { return FirestoreSql.Parse(sql); }
        catch (FormatException error) { throw new InvalidOperationException($"SQL per Firebase: {error.Message}", error); }
    }

    /// <summary>
    /// I filtri della griglia scrivono i valori come testo ('5', 'true', '2024-01-31'): Firestore confronta anche il tipo,
    /// quindi si riportano al tipo rilevato del campo.
    /// </summary>
    private static FirestoreCondition? CoerceCondition(IFirestoreStore store, string collection, FirestoreCondition? condition) => condition switch
    {
        null => null,
        FirestoreAnd all => new FirestoreAnd(all.Conditions.Select(c => CoerceCondition(store, collection, c)!).ToArray()),
        FirestoreOr any => new FirestoreOr(any.Conditions.Select(c => CoerceCondition(store, collection, c)!).ToArray()),
        FirestoreComparison { IsDocumentId: false } comparison when FieldType(store, collection, comparison.Field) is { } type && !comparison.Operator.StartsWith("array-", StringComparison.Ordinal) =>
            comparison with
            {
                Value = comparison.Value is IReadOnlyList<object?> list && comparison.Operator is "in" or "not-in"
                    ? list.Select(v => FirestoreValues.Coerce(v, type)).ToArray()
                    : FirestoreValues.Coerce(comparison.Value, type)
            },
        _ => condition,
    };

    private static FirestoreQuery Coerced(IFirestoreStore store, FirestoreQuery query) => query with { Where = CoerceCondition(store, query.Collection, query.Where) };

    public async Task<QueryResult> ExecuteAsync(DbConnection connection, string sql, int maxRows, CancellationToken cancellationToken)
    {
        var firestore = Firestore(connection);
        var trimmed = sql.Trim().TrimEnd(';').Trim();
        // Solo commenti (es. la «struttura» di una collezione nei trasferimenti): non c'è niente da eseguire.
        if (FirestoreSql.Split(trimmed).FirstOrDefault() is null) return Affected(0);
        switch (trimmed.ToUpperInvariant())
        {
            case "BEGIN" or "BEGIN TRANSACTION" or "START TRANSACTION":
                if (firestore.Pending is not null) throw new InvalidOperationException("È già aperta una transazione: usa COMMIT o ROLLBACK.");
                firestore.Pending = [];
                return Affected(0);
            case "COMMIT":
                var pending = firestore.Pending ?? [];
                firestore.Pending = null;
                await ApplyInBatchesAsync(firestore.Store, pending, atomic: true, cancellationToken).ConfigureAwait(false);
                return Affected(pending.Count);
            case "ROLLBACK":
                var discarded = firestore.Pending?.Count ?? 0;
                firestore.Pending = null;
                return Affected(discarded);
        }

        var statement = Parse(sql);
        var store = firestore.Store;
        switch (statement)
        {
            case FirestoreShowCollections show:
                var names = await store.ListCollectionsAsync(show.DocumentPath, cancellationToken).ConfigureAwait(false);
                return new QueryResult([new ColumnInfo(_container.ToLowerInvariant(), "string", false)], names.Select(n => (IReadOnlyList<object?>)[n]).ToArray(), -1, false);
            case FirestoreSelect { CountOnly: true } count:
                var total = await store.CountAsync(Coerced(store, count.Query), cancellationToken).ConfigureAwait(false);
                return new QueryResult([new ColumnInfo("COUNT(*)", "integer", false)], [[total]], -1, false);
            case FirestoreSelect select:
                var limit = maxRows > 0 ? Math.Min(select.Query.Limit ?? int.MaxValue, maxRows + 1) : select.Query.Limit;
                var documents = new List<FirestoreDocument>();
                await foreach (var document in store.QueryAsync(Coerced(store, select.Query) with { Limit = limit }, cancellationToken).ConfigureAwait(false)) documents.Add(document);
                var truncated = maxRows > 0 && documents.Count > maxRows;
                if (truncated) documents.RemoveAt(documents.Count - 1);
                var (columns, project) = Projection(select, documents, store);
                var rows = documents.Select(project);
                if (select.Distinct) rows = rows.DistinctBy(row => string.Join("\u001f", row.Select(v => FirestoreValues.ToJson(v))));
                return new QueryResult(columns, rows.ToArray(), -1, truncated);
            default:
                if (firestore.ReadOnly) throw new InvalidOperationException("Connessione in sola lettura: Navifox non modifica i documenti.");
                var writes = await WritesAsync(store, statement, cancellationToken).ConfigureAwait(false);
                if (firestore.Pending is { } buffer)
                {
                    if (buffer.Count + writes.Count > FirestoreLimits.MaxBatchWrites)
                        throw new InvalidOperationException($"Una transazione {_label} accetta al massimo {FirestoreLimits.MaxBatchWrites} modifiche: salva a gruppi.");
                    buffer.AddRange(writes);
                }
                else await ApplyInBatchesAsync(store, writes, atomic: false, cancellationToken).ConfigureAwait(false);
                return Affected(writes.Count);
        }
    }

    private static QueryResult Affected(int count) => new([], [], count, false);

    private async Task ApplyInBatchesAsync(IFirestoreStore store, IReadOnlyList<FirestoreWrite> writes, bool atomic, CancellationToken cancellationToken)
    {
        if (writes.Count == 0) return;
        if (atomic && writes.Count > FirestoreLimits.MaxBatchWrites)
            throw new InvalidOperationException($"Una transazione {_label} accetta al massimo {FirestoreLimits.MaxBatchWrites} modifiche: salva a gruppi.");
        foreach (var chunk in writes.Chunk(FirestoreLimits.MaxBatchWrites))
            await store.ApplyAsync(chunk, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Scritture di un INSERT/UPDATE/DELETE; UPDATE e DELETE leggono prima i documenti che rispettano la condizione.</summary>
    private static async Task<IReadOnlyList<FirestoreWrite>> WritesAsync(IFirestoreStore store, FirestoreStatement statement, CancellationToken cancellationToken)
    {
        switch (statement)
        {
            case FirestoreInsert insert:
                var writes = new List<FirestoreWrite>();
                foreach (var row in insert.Rows)
                {
                    string? id = null;
                    var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
                    for (var i = 0; i < insert.Columns.Count; i++)
                    {
                        if (insert.Columns[i] == FirestoreQuery.DocumentIdField)
                        {
                            id = row[i] is null ? null : Convert.ToString(row[i], System.Globalization.CultureInfo.InvariantCulture);
                            if (string.IsNullOrWhiteSpace(id)) id = null;
                            else if (id.Contains('/')) throw new InvalidOperationException($"L'id del documento non può contenere «/»: {id}");
                            continue;
                        }
                        fields[insert.Columns[i]] = FirestoreValues.Coerce(row[i], FieldType(store, insert.Collection, [insert.Columns[i]]));
                    }
                    writes.Add(new FirestoreCreate(insert.Collection, id, fields) { Overwrite = insert.Replace && id is not null });
                }
                return writes;
            case FirestoreUpdate update:
                var assignments = update.Assignments
                    .Select(a => KeyValuePair.Create(a.Key, FirestoreValues.Coerce(a.Value, FieldType(store, update.Collection, a.Key)))).ToArray();
                return (await MatchingIdsAsync(store, update.Collection, update.Where, cancellationToken).ConfigureAwait(false))
                    .Select(id => (FirestoreWrite)new FirestoreUpdateWrite(update.Collection, id, assignments)).ToArray();
            case FirestoreDelete delete:
                return (await MatchingIdsAsync(store, delete.Collection, delete.Where, cancellationToken).ConfigureAwait(false))
                    .Select(id => (FirestoreWrite)new FirestoreDeleteWrite(delete.Collection, id)).ToArray();
            default:
                throw new InvalidOperationException("Istruzione non supportata.");
        }
    }

    /// <summary>Id dei documenti da modificare; con «__id = …» o «__id IN (…)» si leggono direttamente, senza query.</summary>
    private static async Task<IReadOnlyList<string>> MatchingIdsAsync(IFirestoreStore store, string collection, FirestoreCondition where, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? direct = where switch
        {
            FirestoreComparison { IsDocumentId: true, Operator: "==", Value: string id } => [id],
            FirestoreComparison { IsDocumentId: true, Operator: "in", Value: IReadOnlyList<object?> ids } => ids.OfType<string>().ToArray(),
            _ => null,
        };
        if (direct is not null)
        {
            var found = new List<string>();
            foreach (var id in direct)
                if (await store.GetAsync(collection, id, cancellationToken).ConfigureAwait(false) is not null) found.Add(id);
            return found;
        }
        var matches = new List<string>();
        await foreach (var document in store.QueryAsync(new FirestoreQuery(collection, CoerceCondition(store, collection, where)), cancellationToken).ConfigureAwait(false)) matches.Add(document.Id);
        return matches;
    }

    /// <summary>Colonne e righe di una SELECT: quelle richieste, oppure <c>__id</c> e i campi trovati nei documenti.</summary>
    private static (IReadOnlyList<ColumnInfo> Columns, Func<FirestoreDocument, IReadOnlyList<object?>> Project) Projection(FirestoreSelect select, IReadOnlyList<FirestoreDocument> documents, IFirestoreStore store)
    {
        if (select.Columns is null)
        {
            Schemas.TryGetValue(SchemaKey(store, select.Query.Collection), out var known);
            var inferred = documents.Count > 0 ? Infer(documents, known) : known ?? Infer([]);
            return (inferred, d => Row(d, inferred));
        }
        var paths = select.Columns;
        var columns = paths.Select(path => new ColumnInfo(string.Join(".", path),
            path is [FirestoreQuery.DocumentIdField] ? "id" : documents.Select(d => FirestoreValues.Lookup(d.Fields, path, out _)).Where(v => v is not null).Select(FirestoreValues.TypeName).FirstOrDefault() ?? "null",
            path is not [FirestoreQuery.DocumentIdField], IsPrimaryKey: path is [FirestoreQuery.DocumentIdField])).ToArray();
        return (columns, d => paths.Select(path => path is [FirestoreQuery.DocumentIdField] ? d.Id : FirestoreValues.ForDisplay(FirestoreValues.Lookup(d.Fields, path, out _))).ToArray());
    }

    public async IAsyncEnumerable<IReadOnlyList<object?>> StreamRowsAsync(DbConnection connection, string schema, string table, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var columns = await GetColumnsAsync(connection, schema, schema, table, cancellationToken).ConfigureAwait(false);
        await foreach (var document in Firestore(connection).Store.QueryAsync(new FirestoreQuery(table), cancellationToken).ConfigureAwait(false))
            yield return columns.Select(c => c.Name == FirestoreQuery.DocumentIdField ? document.Id : document.Fields.GetValueOrDefault(c.Name)).ToArray();
    }

    public async IAsyncEnumerable<IReadOnlyList<object?>> StreamQueryAsync(DbConnection connection, string sql, Action<IReadOnlyList<ColumnInfo>> onColumns, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Parse(sql) is not FirestoreSelect select || select.CountOnly || select.Distinct)
        {
            var result = await ExecuteAsync(connection, sql, 0, cancellationToken).ConfigureAwait(false);
            onColumns(result.Columns);
            foreach (var row in result.Rows) yield return row;
            yield break;
        }
        var store = Firestore(connection).Store;
        // Le colonne si decidono sul primo blocco di documenti (come per la griglia), poi si prosegue in streaming.
        var head = new List<FirestoreDocument>();
        Func<FirestoreDocument, IReadOnlyList<object?>>? project = null;
        await foreach (var document in store.QueryAsync(Coerced(store, select.Query), cancellationToken).ConfigureAwait(false))
        {
            if (project is null)
            {
                head.Add(document);
                if (head.Count < SampleSize) continue;
                (var columns, project) = Projection(select, head, store);
                onColumns(columns);
                foreach (var buffered in head) yield return project(buffered);
                continue;
            }
            yield return project(document);
        }
        if (project is null)
        {
            var (columns, finalProject) = Projection(select, head, store);
            onColumns(columns);
            foreach (var buffered in head) yield return finalProject(buffered);
        }
    }

    // ───────────────────────── Proprietà e struttura ─────────────────────────

    public Task<IReadOnlyList<KeyValuePair<string, string>>> GetServerPropertiesAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var store = Firestore(connection).Store;
        return Task.FromResult<IReadOnlyList<KeyValuePair<string, string>>>(
        [
            KeyValuePair.Create("Servizio", _kind == DatabaseKind.RealtimeDatabase ? "Firebase Realtime Database" : "Google Cloud Firestore"),
            KeyValuePair.Create("Progetto", store.ProjectId),
            KeyValuePair.Create("Database", store.DatabaseId),
            KeyValuePair.Create("Endpoint", store.EndpointDescription),
        ]);
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetDatabasePropertiesAsync(DbConnection connection, string database, CancellationToken cancellationToken)
    {
        var store = Firestore(connection).Store;
        var collections = await store.ListCollectionsAsync(null, cancellationToken).ConfigureAwait(false);
        return [KeyValuePair.Create("Progetto", store.ProjectId), KeyValuePair.Create("Database", store.DatabaseId), KeyValuePair.Create(_kind == DatabaseKind.RealtimeDatabase ? "Nodi" : "Collezioni", collections.Count.ToString(System.Globalization.CultureInfo.CurrentCulture))];
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetTablePropertiesAsync(DbConnection connection, string database, string schema, string table, CancellationToken cancellationToken)
    {
        var store = Firestore(connection).Store;
        var count = await store.CountAsync(new FirestoreQuery(table), cancellationToken).ConfigureAwait(false);
        Schemas.TryGetValue(SchemaKey(store, table), out var columns);
        columns ??= await GetColumnsAsync(connection, database, schema, table, cancellationToken).ConfigureAwait(false);
        return
        [
            KeyValuePair.Create(_container, table),
            KeyValuePair.Create("Documenti", count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)),
            KeyValuePair.Create("Campi rilevati", (columns.Count - 1).ToString(System.Globalization.CultureInfo.CurrentCulture)),
        ];
    }

    public async Task<TableDdl> GetDdlAsync(DbConnection connection, string database, string schema, string table, bool isView, CancellationToken cancellationToken)
    {
        var columns = await GetColumnsAsync(connection, database, schema, table, cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder();
        text.AppendLine($"-- {_container} {_label} «{table}»: i documenti non hanno uno schema fisso.");
        text.AppendLine($"-- Campi rilevati sui primi {SampleSize} documenti (nome: tipo più frequente):");
        foreach (var column in columns) text.AppendLine($"--   {column.Name}: {column.DataType}");
        text.AppendLine($"-- Esempio: SELECT * FROM {QuoteIdentifier(table)} WHERE campo = 'valore' ORDER BY campo LIMIT 100;");
        return new TableDdl(text.ToString(), []);
    }

    public Task<TableDdl> GetTransferDdlAsync(DbConnection connection, string database, string sourceSchema, string targetSchema, string table, CancellationToken cancellationToken) =>
        // Le collezioni nascono con il primo documento: non serve creare nulla prima dei dati.
        Task.FromResult(new TableDdl($"-- {_container} {QuoteIdentifier(table)}: creato con il primo documento.", []));

    public IReadOnlyList<SchemaObjectKind> SchemaObjectKinds => [];

    public Task<IReadOnlyList<DatabaseObjectInfo>> ListSchemaObjectsAsync(DbConnection connection, string database, string schema, SchemaObjectKind kind, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DatabaseObjectInfo>>([]);

    public Task<string> GetSchemaObjectDefinitionAsync(DbConnection connection, string database, string schema, SchemaObjectKind kind, DatabaseObjectInfo item, CancellationToken cancellationToken) =>
        throw NotForFirestore("Viste, funzioni e trigger");

    public Task<IReadOnlyList<string>> GetRoutineParametersAsync(DbConnection connection, string schema, DatabaseObjectInfo routine, CancellationToken cancellationToken) =>
        throw NotForFirestore("Le funzioni");

    public Task<SequenceInfo> GetSequenceAsync(DbConnection connection, string schema, string name, CancellationToken cancellationToken) =>
        throw NotForFirestore("Le sequenze");

    public Task<TableDesign> GetTableDesignAsync(DbConnection connection, string database, string schema, string table, CancellationToken cancellationToken) =>
        throw NotForFirestore("La progettazione delle tabelle");

    public async Task<SchemaModel> GetSchemaModelAsync(DbConnection connection, string database, string schema, CancellationToken cancellationToken)
    {
        var store = Firestore(connection).Store;
        var tables = new Dictionary<string, IReadOnlyList<ColumnInfo>>(StringComparer.Ordinal);
        foreach (var collection in (await store.ListCollectionsAsync(null, cancellationToken).ConfigureAwait(false)).Take(60))
        {
            if (Schemas.TryGetValue(SchemaKey(store, collection), out var known)) { tables[collection] = known; continue; }
            var sample = new List<FirestoreDocument>();
            await foreach (var document in store.QueryAsync(new FirestoreQuery(collection, Limit: 30), cancellationToken).ConfigureAwait(false)) sample.Add(document);
            tables[collection] = Infer(sample);
        }
        return new SchemaModel(tables, [], new HashSet<string>());
    }

    private NotSupportedException NotForFirestore(string what) => new($"{what} non sono disponibili per {_label}, che è un database documentale senza schema fisso.");

    // ───────────────────────── Server ─────────────────────────

    public Task<QueryResult> GetProcessListAsync(DbConnection connection, CancellationToken cancellationToken) => Task.FromResult(new QueryResult([], [], 0, false));
    public Task<IReadOnlyList<KeyValuePair<string, string>>> GetServerVariablesAsync(DbConnection connection, CancellationToken cancellationToken) => GetServerPropertiesAsync(connection, cancellationToken);
    public Task<IReadOnlyList<KeyValuePair<string, string>>> GetServerStatusAsync(DbConnection connection, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<KeyValuePair<string, string>>>([]);
    public Task<ServerHealth> GetServerHealthAsync(DbConnection connection, CancellationToken cancellationToken) =>
        Task.FromResult(new ServerHealth(_label, null, null, null, null, null, null, null, null));
    public string BuildKillSql(long processId, bool queryOnly) => throw NotForFirestore("Le sessioni del server");
    public Task<IReadOnlyList<CharsetInfo>> ListCharsetsAsync(DbConnection connection, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CharsetInfo>>([]);
    public Task<DatabaseOptions> GetDatabaseOptionsAsync(DbConnection connection, string database, CancellationToken cancellationToken) => Task.FromResult(new DatabaseOptions(database));
    public string BuildCreateDatabaseSql(DatabaseOptions options) => throw new NotSupportedException($"I database {_label} si creano dalla console Firebase o Google Cloud.");
    public IReadOnlyList<string> BuildAlterDatabaseSql(DatabaseOptions current, DatabaseOptions updated) => throw new NotSupportedException($"I database {_label} si gestiscono dalla console Firebase o Google Cloud.");
    public string BuildDropDatabaseSql(string database) => throw new NotSupportedException($"I database {_label} si eliminano dalla console Firebase o Google Cloud.");
    public string MaintenanceDatabase => "(default)";
    public void ClearPools() { }
    public bool SupportsDatabaseRename => false;
    public bool UsesMySqlScriptSyntax => false;
    public IEnumerable<string> SplitScript(string script) => FirestoreSql.Split(script);

    // ───────────────────────── Script ─────────────────────────

    public string DumpHeader(string database) =>
        $"-- Esportazione {_label} di Navifox · database {database} · {DateTime.Now:yyyy-MM-dd HH:mm}\n" +
        $"-- Lo script si può rieseguire su un altro database {_label} con Navifox (Esegui file SQL).\n\n";

    public string DumpFooter() => string.Empty;

    public string BuildInsert(string schema, string table, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<object?>> rows) =>
        // REPLACE: rieseguendo un backup i documenti con lo stesso id vengono sostituiti, non duplicati né rifiutati.
        $"REPLACE INTO {QuoteIdentifier(table)} ({string.Join(", ", columns.Select(QuoteIdentifier))}) VALUES\n" +
        string.Join(",\n", rows.Select(row => "(" + string.Join(", ", row.Select(FormatLiteral)) + ")")) + ";";

    public string FormatLiteral(object? value) => FirestoreSql.FormatLiteral(value);
    public string QuoteIdentifier(string identifier) => FirestoreSql.QuoteIdentifier(identifier);
    public string MapDataType(string genericType) => genericType.ToLowerInvariant() switch
    {
        var t when t.Contains("int") => "integer",
        var t when t.Contains("dec") || t.Contains("num") || t.Contains("float") || t.Contains("double") || t.Contains("real") => "double",
        var t when t.Contains("bool") || t == "bit" => "boolean",
        var t when t.Contains("date") || t.Contains("time") => "timestamp",
        var t when t.Contains("json") => "map",
        var t when t.Contains("blob") || t.Contains("binary") || t.Contains("bytea") => "bytes",
        _ => "string",
    };
}

/// <summary>Firebase Realtime Database: stesso modello e stesso SQL ridotto di Firestore, letture e scritture con l'API REST.</summary>
public sealed class RealtimeDatabaseDialectProvider : FirestoreDialectProvider
{
    public RealtimeDatabaseDialectProvider() : this(null) { }

    public RealtimeDatabaseDialectProvider(Func<ConnectionProfile, CancellationToken, Task<IFirestoreStore>>? storeFactory)
        : base(DatabaseKind.RealtimeDatabase, storeFactory) { }
}
