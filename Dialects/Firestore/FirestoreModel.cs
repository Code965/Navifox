using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Navifox.Dialects.Firestore;

/// <summary>Punto geografico di Firestore.</summary>
public sealed record FirestoreGeoPoint(double Latitude, double Longitude)
{
    public override string ToString() => $"{Latitude.ToString(CultureInfo.InvariantCulture)}, {Longitude.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>Riferimento a un altro documento (percorso relativo al database, es. «clienti/abc»).</summary>
public sealed record FirestoreReference(string Path)
{
    public override string ToString() => Path;
}

/// <summary>Documento letto: id, percorso completo (collezione/id) e campi con valori .NET normalizzati.</summary>
/// <remarks>
/// Valori: string, long, double, bool, DateTime (UTC), byte[], <see cref="FirestoreGeoPoint"/>, <see cref="FirestoreReference"/>,
/// mappe come <c>IReadOnlyDictionary&lt;string, object?&gt;</c>, array come <c>IReadOnlyList&lt;object?&gt;</c>, null.
/// </remarks>
public sealed record FirestoreDocument(string Id, string Path, IReadOnlyDictionary<string, object?> Fields);

/// <summary>Condizione di una query: foglia (campo, operatore, valore) oppure AND/OR di condizioni.</summary>
public abstract record FirestoreCondition;

/// <summary>
/// Confronto su un campo. <see cref="Field"/> è il percorso (segmenti); <c>["__id"]</c> indica l'id del documento.
/// Operatori: ==, !=, &lt;, &lt;=, &gt;, &gt;=, in, not-in, array-contains, array-contains-any, is-null, is-not-null.
/// </summary>
public sealed record FirestoreComparison(IReadOnlyList<string> Field, string Operator, object? Value) : FirestoreCondition
{
    public bool IsDocumentId => Field.Count == 1 && Field[0] == FirestoreQuery.DocumentIdField;
}

public sealed record FirestoreAnd(IReadOnlyList<FirestoreCondition> Conditions) : FirestoreCondition;

public sealed record FirestoreOr(IReadOnlyList<FirestoreCondition> Conditions) : FirestoreCondition;

public sealed record FirestoreOrder(IReadOnlyList<string> Field, bool Descending);

/// <summary>Query su una collezione (percorso «a» oppure «a/id/b» per le sottocollezioni).</summary>
public sealed record FirestoreQuery(
    string Collection,
    FirestoreCondition? Where = null,
    IReadOnlyList<FirestoreOrder>? OrderBy = null,
    int? Limit = null,
    int Offset = 0)
{
    /// <summary>Nome della colonna che rappresenta l'id del documento.</summary>
    public const string DocumentIdField = "__id";
    public IReadOnlyList<FirestoreOrder> Orders => OrderBy ?? [];
}

/// <summary>Accesso a un database Firestore (reale tramite SDK Google, oppure in memoria per i test).</summary>
public interface IFirestoreStore
{
    string ProjectId { get; }
    string DatabaseId { get; }
    /// <summary>Descrizione dell'endpoint (es. «Google Cloud» o «emulatore localhost:8080»).</summary>
    string EndpointDescription { get; }
    /// <summary>Collezioni principali (<paramref name="documentPath"/> null) o sottocollezioni di un documento.</summary>
    Task<IReadOnlyList<string>> ListCollectionsAsync(string? documentPath, CancellationToken cancellationToken);
    IAsyncEnumerable<FirestoreDocument> QueryAsync(FirestoreQuery query, CancellationToken cancellationToken);
    Task<long> CountAsync(FirestoreQuery query, CancellationToken cancellationToken);
    /// <summary>Documento per id; null se non esiste.</summary>
    Task<FirestoreDocument?> GetAsync(string collection, string id, CancellationToken cancellationToken);
    /// <summary>Applica le scritture in modo atomico (tutte o nessuna, al massimo 500); restituisce gli id dei documenti creati, in ordine.</summary>
    Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<FirestoreWrite> writes, CancellationToken cancellationToken);
}

/// <summary>Scrittura da applicare (in un batch atomico).</summary>
public abstract record FirestoreWrite(string Collection);

/// <summary>Crea un documento; con <see cref="Id"/> null l'id è generato. Errore se esiste già.</summary>
public sealed record FirestoreCreate(string Collection, string? Id, IReadOnlyDictionary<string, object?> Fields) : FirestoreWrite(Collection)
{
    /// <summary>REPLACE INTO: se il documento esiste viene sostituito (ripristino dei backup) invece di dare errore.</summary>
    public bool Overwrite { get; init; }
}

/// <summary>Aggiorna i campi indicati (percorsi a segmenti); errore se il documento non esiste.</summary>
public sealed record FirestoreUpdateWrite(string Collection, string Id, IReadOnlyList<KeyValuePair<IReadOnlyList<string>, object?>> Fields) : FirestoreWrite(Collection);

public sealed record FirestoreDeleteWrite(string Collection, string Id) : FirestoreWrite(Collection);

/// <summary>Limite di Firestore per un batch atomico.</summary>
public static class FirestoreLimits
{
    public const int MaxBatchWrites = 500;
}

/// <summary>Conversioni comuni dei valori Firestore (testo per la griglia, JSON, tipi).</summary>
public static class FirestoreValues
{
    public static string TypeName(object? value) => value switch
    {
        null => "null",
        string => "string",
        long or int or short or byte => "integer",
        double or float or decimal => "double",
        bool => "boolean",
        DateTime or DateTimeOffset => "timestamp",
        byte[] => "bytes",
        FirestoreGeoPoint => "geopoint",
        FirestoreReference => "reference",
        IReadOnlyDictionary<string, object?> => "map",
        IReadOnlyList<object?> => "array",
        _ => "string",
    };

    /// <summary>Valore da mostrare nella griglia: mappe e array come JSON, punti come «lat, lng», riferimenti come percorso.</summary>
    public static object? ForDisplay(object? value) => value switch
    {
        IReadOnlyDictionary<string, object?> or IReadOnlyList<object?> => ToJson(value),
        FirestoreGeoPoint or FirestoreReference => value.ToString(),
        _ => value,
    };

    public static string ToJson(object? value) => ToNode(value)?.ToJsonString(new JsonSerializerOptions { WriteIndented = false }) ?? "null";

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        IReadOnlyDictionary<string, object?> map => new JsonObject(map.Select(p => KeyValuePair.Create(p.Key, ToNode(p.Value)))),
        IReadOnlyList<object?> list => new JsonArray(list.Select(ToNode).ToArray()),
        DateTime date => JsonValue.Create(DateTime.SpecifyKind(date, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture)),
        DateTimeOffset date => JsonValue.Create(date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        FirestoreGeoPoint point => new JsonObject { ["latitude"] = point.Latitude, ["longitude"] = point.Longitude },
        FirestoreReference reference => JsonValue.Create(reference.Path),
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        long number => JsonValue.Create(number),
        int number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
    };

    /// <summary>JSON → valori Firestore (oggetti → mappe, array → liste, numeri interi → long).</summary>
    public static object? FromJson(string json) => FromNode(JsonNode.Parse(json));

    private static object? FromNode(JsonNode? node) => node switch
    {
        null => null,
        JsonObject obj => (IReadOnlyDictionary<string, object?>)obj.ToDictionary(p => p.Key, p => FromNode(p.Value)),
        JsonArray array => (IReadOnlyList<object?>)array.Select(FromNode).ToList(),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False => value.GetValue<bool>(),
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => Number(value),
        _ => null,
    };

    // Numeri interi → long, gli altri → double (anche per i valori letti da un documento JSON).
    private static object Number(JsonValue value)
    {
        if (value.TryGetValue<long>(out var whole)) return whole;
        if (value.TryGetValue<JsonElement>(out var element) && element.TryGetInt64(out var parsed)) return parsed;
        return value.GetValue<double>();
    }

    /// <summary>Normalizza i numeri .NET ai tipi di Firestore (interi → long, decimali → double).</summary>
    public static object? Normalize(object? value) => value switch
    {
        int or short or byte or sbyte or ushort or uint => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        ulong big => big <= long.MaxValue ? (long)big : (double)big,
        float or decimal => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        DateTimeOffset date => date.UtcDateTime,
        DateTime date => date.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : date.ToUniversalTime(),
        DBNull => null,
        _ => value,
    };

    /// <summary>
    /// Il testo modificato nella griglia torna al tipo del campo (rilevato dai documenti): JSON per mappe e array,
    /// date per i timestamp, numeri, booleani, «lat, lng» per i punti. Se la conversione non riesce resta testo.
    /// </summary>
    public static object? Coerce(object? value, string? fieldType)
    {
        value = Normalize(value);
        if (value is not string text || fieldType is null or "string" or "null") return value;
        var trimmed = text.Trim();
        switch (fieldType)
        {
            case "map" when trimmed.StartsWith('{'):
            case "array" when trimmed.StartsWith('['):
                try { return FromJson(trimmed); } catch (JsonException) { return value; }
            case "integer" when long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole):
                return whole;
            case "integer" or "double" when double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number):
                return number;
            case "boolean" when trimmed is "1" || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("vero", StringComparison.OrdinalIgnoreCase):
                return true;
            case "boolean" when trimmed is "0" || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("falso", StringComparison.OrdinalIgnoreCase):
                return false;
            case "timestamp" when DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date):
                return date;
            case "timestamp" when DateTime.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeLocal, out var local):
                return local;
            case "geopoint":
                var parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lng)) return new FirestoreGeoPoint(lat, lng);
                return value;
            case "reference" when trimmed.Contains('/'):
                return new FirestoreReference(trimmed.Trim('/'));
        }
        return value;
    }

    /// <summary>Ordine dei tipi di Firestore nelle query (null &lt; bool &lt; numeri &lt; date &lt; stringhe &lt; bytes &lt; riferimenti &lt; punti &lt; array &lt; mappe).</summary>
    private static int TypeRank(object? value) => value switch
    {
        null => 0,
        bool => 1,
        long or double or int or decimal or float => 2,
        DateTime => 3,
        string => 4,
        byte[] => 5,
        FirestoreReference => 6,
        FirestoreGeoPoint => 7,
        IReadOnlyList<object?> => 8,
        IReadOnlyDictionary<string, object?> => 9,
        _ => 10,
    };

    /// <summary>Confronto con le regole di ordinamento di Firestore (usato dall'archivio in memoria).</summary>
    public static int Compare(object? left, object? right)
    {
        left = Normalize(left); right = Normalize(right);
        var rank = TypeRank(left).CompareTo(TypeRank(right));
        if (rank != 0) return rank;
        return (left, right) switch
        {
            (null, null) => 0,
            (bool a, bool b) => a.CompareTo(b),
            (DateTime a, DateTime b) => a.CompareTo(b),
            (string a, string b) => string.CompareOrdinal(a, b),
            (byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b),
            (FirestoreReference a, FirestoreReference b) => string.CompareOrdinal(a.Path, b.Path),
            (FirestoreGeoPoint a, FirestoreGeoPoint b) => a.Latitude != b.Latitude ? a.Latitude.CompareTo(b.Latitude) : a.Longitude.CompareTo(b.Longitude),
            (IReadOnlyList<object?> a, IReadOnlyList<object?> b) => CompareLists(a, b),
            (IReadOnlyDictionary<string, object?> a, IReadOnlyDictionary<string, object?> b) => ToJson(a).CompareTo(ToJson(b)),
            _ when left is long or double && right is long or double => Convert.ToDouble(left, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(right, CultureInfo.InvariantCulture)),
            _ => 0,
        };
    }

    private static int CompareLists(IReadOnlyList<object?> a, IReadOnlyList<object?> b)
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            if (Compare(a[i], b[i]) is var c and not 0) return c;
        return a.Count.CompareTo(b.Count);
    }

    public static bool AreEqual(object? left, object? right) =>
        TypeRank(Normalize(left)) == TypeRank(Normalize(right)) && Compare(left, right) == 0;

    /// <summary>Valore di un campo annidato (percorso a segmenti); <c>found</c> è falso se manca.</summary>
    public static object? Lookup(IReadOnlyDictionary<string, object?> fields, IReadOnlyList<string> path, out bool found)
    {
        object? current = fields;
        foreach (var segment in path)
        {
            if (current is IReadOnlyDictionary<string, object?> map && map.TryGetValue(segment, out var next)) current = next;
            else { found = false; return null; }
        }
        found = true;
        return current;
    }
}
