using System.Runtime.CompilerServices;

namespace Navifox.Dialects.Firestore;

/// <summary>
/// Archivio Firestore in memoria con le stesse regole di filtro e ordinamento: serve ai test e a provare l'interfaccia senza un progetto Google.
/// </summary>
public sealed class InMemoryFirestoreStore(string projectId = "demo-progetto", string databaseId = "(default)") : IFirestoreStore
{
    private readonly Dictionary<string, SortedDictionary<string, Dictionary<string, object?>>> _collections = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private int _sequence;

    public string ProjectId { get; } = projectId;
    public string DatabaseId { get; } = databaseId;
    public string EndpointDescription => "in memoria";

    /// <summary>Letture eseguite (documenti restituiti), per verificare quanti documenti carica il provider.</summary>
    public int DocumentsRead { get; private set; }

    public void Seed(string collection, string id, IReadOnlyDictionary<string, object?> fields)
    {
        lock (_gate) Collection(collection)[id] = fields.ToDictionary(p => p.Key, p => FirestoreValues.Normalize(p.Value));
    }

    private SortedDictionary<string, Dictionary<string, object?>> Collection(string path)
    {
        if (!_collections.TryGetValue(path, out var docs)) _collections[path] = docs = new SortedDictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        return docs;
    }

    public Task<IReadOnlyList<string>> ListCollectionsAsync(string? documentPath, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var prefix = documentPath is null ? null : documentPath.Trim('/') + "/";
            IReadOnlyList<string> names = _collections.Where(p => p.Value.Count > 0).Select(p => p.Key)
                .Select(path => prefix is null ? (path.Contains('/') ? null : path) : path.StartsWith(prefix, StringComparison.Ordinal) && !path[prefix.Length..].Contains('/') ? path[prefix.Length..] : null)
                .OfType<string>().Distinct().Order(StringComparer.Ordinal).ToArray();
            return Task.FromResult(names);
        }
    }

    public async IAsyncEnumerable<FirestoreDocument> QueryAsync(FirestoreQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        List<FirestoreDocument> result;
        lock (_gate) result = Run(query).ToList();
        foreach (var document in result)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DocumentsRead++;
            yield return document;
        }
        await Task.CompletedTask;
    }

    private IEnumerable<FirestoreDocument> Run(FirestoreQuery query)
    {
        if (!_collections.TryGetValue(query.Collection, out var docs)) return [];
        var all = docs.Select(p => new FirestoreDocument(p.Key, $"{query.Collection}/{p.Key}", Copy(p.Value)));
        if (query.Where is { } where) all = all.Where(d => Matches(d, where));
        // Come Firestore: ordinando per un campo si escludono i documenti che non lo hanno.
        foreach (var order in query.Orders) all = all.Where(d => order.Field is [FirestoreQuery.DocumentIdField] || Has(d, order.Field));
        IOrderedEnumerable<FirestoreDocument>? sorted = null;
        foreach (var order in query.Orders)
        {
            Func<FirestoreDocument, object?> key = d => Value(d, order.Field);
            var comparer = Comparer<object?>.Create(FirestoreValues.Compare);
            sorted = sorted is null
                ? order.Descending ? all.OrderByDescending(key, comparer) : all.OrderBy(key, comparer)
                : order.Descending ? sorted.ThenByDescending(key, comparer) : sorted.ThenBy(key, comparer);
        }
        all = sorted?.ThenBy(d => d.Id, StringComparer.Ordinal) ?? all;
        all = all.Skip(query.Offset);
        if (query.Limit is { } limit) all = all.Take(limit);
        return all;
    }

    private static IReadOnlyDictionary<string, object?> Copy(Dictionary<string, object?> fields) => new Dictionary<string, object?>(fields);

    private static bool Has(FirestoreDocument document, IReadOnlyList<string> field)
    {
        FirestoreValues.Lookup(document.Fields, field, out var found);
        return found;
    }

    private static object? Value(FirestoreDocument document, IReadOnlyList<string> field) =>
        field is [FirestoreQuery.DocumentIdField] ? document.Id : FirestoreValues.Lookup(document.Fields, field, out _);

    private static bool Matches(FirestoreDocument document, FirestoreCondition condition) => condition switch
    {
        FirestoreAnd all => all.Conditions.All(c => Matches(document, c)),
        FirestoreOr any => any.Conditions.Any(c => Matches(document, c)),
        FirestoreComparison comparison => Compare(document, comparison),
        _ => false,
    };

    private static bool Compare(FirestoreDocument document, FirestoreComparison comparison)
    {
        object? value;
        bool found;
        if (comparison.IsDocumentId) { value = document.Id; found = true; }
        else value = FirestoreValues.Lookup(document.Fields, comparison.Field, out found);
        var target = FirestoreValues.Normalize(comparison.Value);
        return comparison.Operator switch
        {
            "is-null" => found && value is null,
            "is-not-null" => found && value is not null,
            // Firestore: != e NOT IN escludono i documenti senza il campo.
            "!=" => found && !FirestoreValues.AreEqual(value, target),
            "not-in" => found && value is not null && target is IReadOnlyList<object?> excluded && !excluded.Any(x => FirestoreValues.AreEqual(value, x)),
            "in" => found && target is IReadOnlyList<object?> list && list.Any(x => FirestoreValues.AreEqual(value, x)),
            "array-contains" => found && value is IReadOnlyList<object?> items && items.Any(x => FirestoreValues.AreEqual(x, target)),
            "array-contains-any" => found && value is IReadOnlyList<object?> items2 && target is IReadOnlyList<object?> wanted && items2.Any(x => wanted.Any(w => FirestoreValues.AreEqual(x, w))),
            "==" => found && FirestoreValues.AreEqual(value, target),
            // I confronti di ordine valgono solo tra valori dello stesso tipo, come in Firestore.
            "<" => found && SameKind(value, target) && FirestoreValues.Compare(value, target) < 0,
            "<=" => found && SameKind(value, target) && FirestoreValues.Compare(value, target) <= 0,
            ">" => found && SameKind(value, target) && FirestoreValues.Compare(value, target) > 0,
            ">=" => found && SameKind(value, target) && FirestoreValues.Compare(value, target) >= 0,
            _ => false,
        };
    }

    private static bool SameKind(object? a, object? b)
    {
        var left = FirestoreValues.TypeName(a);
        var right = FirestoreValues.TypeName(b);
        return left == right || (left is "integer" or "double" && right is "integer" or "double");
    }

    public async Task<long> CountAsync(FirestoreQuery query, CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        lock (_gate) return Run(query with { Limit = null, Offset = 0 }).LongCount();
    }

    public Task<FirestoreDocument?> GetAsync(string collection, string id, CancellationToken cancellationToken)
    {
        lock (_gate)
            return Task.FromResult(_collections.TryGetValue(collection, out var docs) && docs.TryGetValue(id, out var fields)
                ? new FirestoreDocument(id, $"{collection}/{id}", Copy(fields)) : null);
    }

    public Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<FirestoreWrite> writes, CancellationToken cancellationToken)
    {
        if (writes.Count > FirestoreLimits.MaxBatchWrites) throw new InvalidOperationException($"Firestore accetta al massimo {FirestoreLimits.MaxBatchWrites} scritture per volta.");
        lock (_gate)
        {
            // Tutto o niente: si lavora su una copia e la si sostituisce solo se ogni scrittura riesce.
            var snapshot = _collections.ToDictionary(p => p.Key, p => new SortedDictionary<string, Dictionary<string, object?>>(
                p.Value.ToDictionary(d => d.Key, d => new Dictionary<string, object?>(d.Value)), StringComparer.Ordinal), StringComparer.Ordinal);
            var created = new List<string>();
            foreach (var write in writes)
            {
                if (!snapshot.TryGetValue(write.Collection, out var docs)) snapshot[write.Collection] = docs = new(StringComparer.Ordinal);
                switch (write)
                {
                    case FirestoreCreate create:
                        var id = create.Id ?? $"auto{++_sequence:D6}";
                        if (!create.Overwrite && docs.ContainsKey(id)) throw new InvalidOperationException($"Il documento «{write.Collection}/{id}» esiste già.");
                        docs[id] = create.Fields.ToDictionary(p => p.Key, p => FirestoreValues.Normalize(p.Value));
                        created.Add(id);
                        break;
                    case FirestoreUpdateWrite update:
                        if (!docs.TryGetValue(update.Id, out var document)) throw new InvalidOperationException($"Il documento «{write.Collection}/{update.Id}» non esiste più.");
                        foreach (var (path, value) in update.Fields) Assign(document, path, value);
                        break;
                    case FirestoreDeleteWrite delete:
                        docs.Remove(delete.Id);
                        break;
                }
            }
            _collections.Clear();
            foreach (var (name, docs) in snapshot) _collections[name] = docs;
            return Task.FromResult<IReadOnlyList<string>>(created);
        }
    }

    private static void Assign(Dictionary<string, object?> document, IReadOnlyList<string> path, object? value)
    {
        var target = document;
        for (var i = 0; i < path.Count - 1; i++)
        {
            var copy = target.TryGetValue(path[i], out var next) && next is IReadOnlyDictionary<string, object?> map
                ? new Dictionary<string, object?>(map) : new Dictionary<string, object?>();
            target[path[i]] = copy;
            target = copy;
        }
        target[path[^1]] = FirestoreValues.Normalize(value);
    }
}
