using System.Runtime.CompilerServices;
using Google.Cloud.Firestore;
using Grpc.Core;

namespace Navifox.Dialects.Firestore;

/// <summary>Accesso a Firestore tramite l'SDK ufficiale Google (progetto reale o emulatore).</summary>
public sealed class GoogleFirestoreStore : IFirestoreStore
{
    private readonly FirestoreDb _db;

    private GoogleFirestoreStore(FirestoreDb db, string endpoint)
    {
        _db = db;
        EndpointDescription = endpoint;
    }

    public string ProjectId => _db.ProjectId;
    public string DatabaseId => _db.DatabaseId;
    public string EndpointDescription { get; }

    /// <summary>
    /// Collegamento: <paramref name="credentialsJson"/> è il contenuto della chiave del service account (null = credenziali predefinite
    /// dell'ambiente, es. <c>gcloud auth application-default login</c>); con <paramref name="emulatorHost"/> («host:porta») si usa l'emulatore.
    /// </summary>
    public static async Task<GoogleFirestoreStore> ConnectAsync(string projectId, string databaseId, string? credentialsJson, string? emulatorHost, CancellationToken cancellationToken)
    {
        var builder = new FirestoreDbBuilder
        {
            ProjectId = projectId,
            DatabaseId = string.IsNullOrWhiteSpace(databaseId) ? "(default)" : databaseId,
        };
        string endpoint;
        if (!string.IsNullOrWhiteSpace(emulatorHost))
        {
            builder.Endpoint = emulatorHost.Trim();
            builder.ChannelCredentials = ChannelCredentials.Insecure;
            endpoint = $"emulatore {emulatorHost.Trim()}";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(credentialsJson))
                builder.GoogleCredential = Google.Apis.Auth.OAuth2.CredentialFactory.FromJson<Google.Apis.Auth.OAuth2.ServiceAccountCredential>(credentialsJson).ToGoogleCredential();
            endpoint = "Google Cloud";
        }
        var db = await builder.BuildAsync(cancellationToken).ConfigureAwait(false);
        return new GoogleFirestoreStore(db, endpoint);
    }

    private CollectionReference Collection(string path) => _db.Collection(path.Trim('/'));

    public async Task<IReadOnlyList<string>> ListCollectionsAsync(string? documentPath, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        var source = documentPath is null ? _db.ListRootCollectionsAsync() : _db.Document(documentPath.Trim('/')).ListCollectionsAsync();
        await foreach (var collection in source.WithCancellation(cancellationToken).ConfigureAwait(false)) names.Add(collection.Id);
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private Query Build(FirestoreQuery query, bool forCount = false)
    {
        Query result = Collection(query.Collection);
        if (query.Where is { } where) result = result.Where(ToFilter(query.Collection, where));
        if (forCount) return result;
        foreach (var order in query.Orders)
        {
            var path = ToPath(order.Field);
            result = order.Descending ? result.OrderByDescending(path) : result.OrderBy(path);
        }
        if (query.Offset > 0) result = result.Offset(query.Offset);
        if (query.Limit is { } limit) result = result.Limit(limit);
        return result;
    }

    private static FieldPath ToPath(IReadOnlyList<string> field) =>
        field is [FirestoreQuery.DocumentIdField] ? FieldPath.DocumentId : new FieldPath(field.ToArray());

    private Filter ToFilter(string collection, FirestoreCondition condition)
    {
        switch (condition)
        {
            case FirestoreAnd all: return Filter.And(all.Conditions.Select(c => ToFilter(collection, c)));
            case FirestoreOr any: return Filter.Or(any.Conditions.Select(c => ToFilter(collection, c)));
            case FirestoreComparison c:
                var path = ToPath(c.Field);
                var value = c.IsDocumentId ? DocumentIdValue(collection, c.Value) : ToFirestore(c.Value);
                return c.Operator switch
                {
                    "==" => Filter.EqualTo(path, value),
                    "!=" => Filter.NotEqualTo(path, value),
                    "<" => Filter.LessThan(path, value),
                    "<=" => Filter.LessThanOrEqualTo(path, value),
                    ">" => Filter.GreaterThan(path, value),
                    ">=" => Filter.GreaterThanOrEqualTo(path, value),
                    "in" => Filter.InArray(path, (System.Collections.IEnumerable)value!),
                    "not-in" => Filter.NotInArray(path, (System.Collections.IEnumerable)value!),
                    "array-contains" => Filter.ArrayContains(path, value),
                    "array-contains-any" => Filter.ArrayContainsAny(path, (System.Collections.IEnumerable)value!),
                    "is-null" => Filter.EqualTo(path, null),
                    "is-not-null" => Filter.NotEqualTo(path, null),
                    _ => throw new NotSupportedException($"Operatore non supportato: {c.Operator}"),
                };
            default: throw new NotSupportedException("Condizione non supportata.");
        }
    }

    // Per l'id del documento Firestore vuole riferimenti: 'abc' diventa collezione/abc.
    private object? DocumentIdValue(string collection, object? value) => value switch
    {
        string id => Collection(collection).Document(id),
        IReadOnlyList<object?> ids => ids.Select(id => DocumentIdValue(collection, id)).ToList(),
        _ => ToFirestore(value),
    };

    public async IAsyncEnumerable<FirestoreDocument> QueryAsync(FirestoreQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var snapshot in Build(query).StreamAsync(cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
            yield return ToDocument(snapshot);
    }

    public async Task<long> CountAsync(FirestoreQuery query, CancellationToken cancellationToken)
    {
        var snapshot = await Build(query, forCount: true).Count().GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Count ?? 0;
    }

    public async Task<FirestoreDocument?> GetAsync(string collection, string id, CancellationToken cancellationToken)
    {
        var snapshot = await Collection(collection).Document(id).GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Exists ? ToDocument(snapshot) : null;
    }

    public async Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<FirestoreWrite> writes, CancellationToken cancellationToken)
    {
        if (writes.Count == 0) return [];
        var batch = _db.StartBatch();
        var created = new List<string>();
        foreach (var write in writes)
        {
            switch (write)
            {
                case FirestoreCreate create:
                    var reference = create.Id is null ? Collection(create.Collection).Document() : Collection(create.Collection).Document(create.Id);
                    var data = create.Fields.ToDictionary(p => p.Key, p => ToFirestore(p.Value));
                    if (create.Overwrite) batch.Set(reference, data);
                    else batch.Create(reference, data);
                    created.Add(reference.Id);
                    break;
                case FirestoreUpdateWrite update:
                    batch.Update(Collection(update.Collection).Document(update.Id), update.Fields.ToDictionary(p => new FieldPath(p.Key.ToArray()), p => ToFirestore(p.Value)));
                    break;
                case FirestoreDeleteWrite delete:
                    batch.Delete(Collection(delete.Collection).Document(delete.Id));
                    break;
            }
        }
        await batch.CommitAsync(cancellationToken).ConfigureAwait(false);
        return created;
    }

    private static FirestoreDocument ToDocument(DocumentSnapshot snapshot)
    {
        var fields = snapshot.ToDictionary().ToDictionary(p => p.Key, p => FromFirestore(p.Value));
        return new FirestoreDocument(snapshot.Id, RelativePath(snapshot.Reference), fields);
    }

    private static string RelativePath(DocumentReference reference)
    {
        // projects/p/databases/d/documents/a/b → a/b
        var path = reference.Path;
        var marker = path.IndexOf("/documents/", StringComparison.Ordinal);
        return marker < 0 ? path : path[(marker + "/documents/".Length)..];
    }

    private static object? FromFirestore(object? value) => value switch
    {
        null => null,
        Timestamp timestamp => timestamp.ToDateTime(),
        GeoPoint point => new FirestoreGeoPoint(point.Latitude, point.Longitude),
        DocumentReference reference => new FirestoreReference(RelativePath(reference)),
        Blob blob => blob.ByteString.ToByteArray(),
        IDictionary<string, object> map => (IReadOnlyDictionary<string, object?>)map.ToDictionary(p => p.Key, p => FromFirestore(p.Value)),
        System.Collections.IList list => (IReadOnlyList<object?>)list.Cast<object?>().Select(FromFirestore).ToList(),
        _ => FirestoreValues.Normalize(value),
    };

    private object? ToFirestore(object? value) => FirestoreValues.Normalize(value) switch
    {
        null => null,
        DateTime date => Timestamp.FromDateTime(DateTime.SpecifyKind(date, DateTimeKind.Utc)),
        FirestoreGeoPoint point => new GeoPoint(point.Latitude, point.Longitude),
        FirestoreReference reference => _db.Document(reference.Path),
        byte[] bytes => Blob.CopyFrom(bytes),
        IReadOnlyDictionary<string, object?> map => map.ToDictionary(p => p.Key, p => ToFirestore(p.Value)),
        IReadOnlyList<object?> list => list.Select(ToFirestore).ToList(),
        var other => other,
    };
}
