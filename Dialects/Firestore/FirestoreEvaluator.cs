namespace Navifox.Dialects.Firestore;

/// <summary>Valutazione lato client di filtri, ordinamento e paginazione (archivio in memoria, Realtime Database).</summary>
public static class FirestoreEvaluator
{
    /// <summary>Filtra, ordina e pagina dei documenti già letti, con le regole di Firestore.</summary>
    public static IEnumerable<FirestoreDocument> Apply(IEnumerable<FirestoreDocument> documents, FirestoreQuery query)
    {
        var all = documents;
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

    private static bool Has(FirestoreDocument document, IReadOnlyList<string> field)
    {
        FirestoreValues.Lookup(document.Fields, field, out var found);
        return found;
    }

    private static object? Value(FirestoreDocument document, IReadOnlyList<string> field) =>
        field is [FirestoreQuery.DocumentIdField] ? document.Id : FirestoreValues.Lookup(document.Fields, field, out _);

    public static bool Matches(FirestoreDocument document, FirestoreCondition condition) => condition switch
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
}
