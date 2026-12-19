using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Apis.Auth.OAuth2;

namespace Navifox.Dialects.Firestore;

/// <summary>
/// Firebase Realtime Database tramite l'API REST, con lo stesso modello dei documenti di Firestore:
/// i nodi di primo livello (o un percorso «utenti/abc/vinili») sono collezioni, i loro figli documenti (chiave = <c>__id</c>).
/// Un figlio che non è un oggetto diventa un documento con il solo campo <see cref="ValueField"/>.
/// Le scritture di un batch diventano un unico aggiornamento multi-percorso, che il database applica in modo atomico.
/// </summary>
public sealed class RealtimeDatabaseStore : IFirestoreStore
{
    /// <summary>Campo che rappresenta il valore di un figlio semplice (testo, numero, booleano) invece di un oggetto.</summary>
    public const string ValueField = "__value";

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(2) };
    private static readonly string[] Scopes = ["https://www.googleapis.com/auth/firebase.database", "https://www.googleapis.com/auth/userinfo.email"];

    private readonly Uri _base;
    private readonly string? _namespace;
    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string?>> _token;

    /// <param name="baseUrl">URL del database, es. https://progetto-default-rtdb.europe-west1.firebasedatabase.app</param>
    /// <param name="namespaceName">Solo per l'emulatore: nome del database (parametro «ns»).</param>
    /// <param name="token">Token OAuth da inviare (null = nessuna autenticazione).</param>
    public RealtimeDatabaseStore(Uri baseUrl, string? namespaceName, HttpClient http, Func<CancellationToken, Task<string?>> token)
    {
        _base = new Uri(baseUrl.GetLeftPart(UriPartial.Authority) + "/");
        _namespace = namespaceName;
        _http = http;
        _token = token;
        DatabaseId = namespaceName ?? _base.Host.Split('.')[0];
        ProjectId = _base.Host;
    }

    public string ProjectId { get; }
    public string DatabaseId { get; }
    public string EndpointDescription => _base.GetLeftPart(UriPartial.Authority) + (_namespace is null ? string.Empty : $" (ns={_namespace})");

    /// <summary>URL inserito dall'utente → URL https normalizzato (accetta anche il solo nome host).</summary>
    public static Uri NormalizeUrl(string url)
    {
        var text = url.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || string.IsNullOrEmpty(uri.Host))
            throw new InvalidOperationException("L'URL del Realtime Database non è valido: copialo dalla console Firebase › Realtime Database (es. https://progetto-default-rtdb.europe-west1.firebasedatabase.app).");
        return uri;
    }

    /// <summary>Connessione a Google: chiave del service account (JSON) o credenziali predefinite; con l'emulatore nessuna chiave.</summary>
    public static async Task<RealtimeDatabaseStore> ConnectAsync(string url, string? credentialsJson, string? emulatorHost, CancellationToken cancellationToken)
    {
        var uri = NormalizeUrl(url);
        RealtimeDatabaseStore store;
        if (!string.IsNullOrWhiteSpace(emulatorHost))
        {
            // Emulatore: http://host:porta/?ns=<nome database>; «owner» salta le regole di sicurezza.
            var emulator = new Uri("http://" + emulatorHost.Trim().Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase));
            store = new RealtimeDatabaseStore(emulator, uri.Host.Split('.')[0], SharedHttp, _ => Task.FromResult<string?>("owner"));
        }
        else
        {
            GoogleCredential credential;
            try
            {
                credential = credentialsJson is null
                    ? await GoogleCredential.GetApplicationDefaultAsync(cancellationToken).ConfigureAwait(false)
                    : CredentialFactory.FromJson<ServiceAccountCredential>(credentialsJson).ToGoogleCredential();
            }
            catch (InvalidOperationException error) when (credentialsJson is null)
            {
                throw new InvalidOperationException("Nessuna credenziale Google trovata: carica la chiave JSON del service account nella connessione, oppure esegui «gcloud auth application-default login».", error);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
            {
                throw new InvalidOperationException($"La chiave JSON del service account non è valida: {error.Message}", error);
            }
            var scoped = credential.CreateScoped(Scopes);
            store = new RealtimeDatabaseStore(uri, null, SharedHttp, async token => await ((ITokenAccess)scoped).GetAccessTokenForRequestAsync(cancellationToken: token).ConfigureAwait(false));
        }
        // Verifica subito URL e permessi: elenco dei nodi di primo livello (solo le chiavi).
        try { await store.ListCollectionsAsync(null, cancellationToken).ConfigureAwait(false); }
        catch (RegionRedirectException redirect)
        {
            // Il database è in un'altra regione: Firebase indica l'URL giusto e si prosegue con quello.
            store = new RealtimeDatabaseStore(redirect.Url, null, store._http, store._token);
            await store.ListCollectionsAsync(null, cancellationToken).ConfigureAwait(false);
        }
        return store;
    }

    // ───────────────────────── HTTP ─────────────────────────

    private Uri Url(string? path, params (string Name, string Value)[] parameters)
    {
        var segments = string.IsNullOrEmpty(path) ? string.Empty : string.Join("/", path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        var query = parameters.Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value)}").ToList();
        if (_namespace is not null) query.Add($"ns={Uri.EscapeDataString(_namespace)}");
        return new Uri(_base, segments + ".json" + (query.Count == 0 ? string.Empty : "?" + string.Join("&", query)));
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, Uri url, JsonNode? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        if (await _token(cancellationToken).ConfigureAwait(false) is { Length: > 0 } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode, text);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private Task<JsonNode?> GetAsync(string? path, CancellationToken cancellationToken, params (string, string)[] parameters) =>
        SendAsync(HttpMethod.Get, Url(path, parameters), null, cancellationToken);

    /// <summary>Errori dell'API REST in italiano, con l'indicazione di cosa fare.</summary>
    private Exception Failure(HttpStatusCode status, string body)
    {
        string? detail = null;
        try { detail = JsonNode.Parse(body)?["error"]?.GetValue<string>(); } catch (JsonException) { }
        detail ??= body.Length > 300 ? body[..300] : body;
        if (detail.Contains("different region", StringComparison.OrdinalIgnoreCase)
            && System.Text.RegularExpressions.Regex.Match(detail, @"https://[^\s""']+") is { Success: true } match
            && Uri.TryCreate(match.Value.TrimEnd('.', '/'), UriKind.Absolute, out var regional))
            return new RegionRedirectException(regional, detail);
        if (detail.Contains("ensure that you have the URL", StringComparison.OrdinalIgnoreCase) || status == HttpStatusCode.NotFound)
            return new InvalidOperationException($"Il Realtime Database «{_base.Host}» non esiste o l'URL non è corretto: copialo dalla console Firebase › Realtime Database, in cima ai dati.");
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || detail.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
            return new InvalidOperationException("Accesso negato dal Realtime Database: usa la chiave di un service account del progetto (Firebase › Impostazioni progetto › Account di servizio) con un ruolo che può leggere il database, ad esempio «Firebase Realtime Database Admin».");
        if (detail.Contains("Index not defined", StringComparison.OrdinalIgnoreCase))
            return new InvalidOperationException($"Il Realtime Database chiede un indice per questa query: {detail}");
        return new InvalidOperationException($"Realtime Database ({(int)status}): {detail}");
    }

    // ───────────────────────── Lettura ─────────────────────────

    public async Task<IReadOnlyList<string>> ListCollectionsAsync(string? documentPath, CancellationToken cancellationToken)
    {
        var node = await GetAsync(documentPath, cancellationToken, ("shallow", "true")).ConfigureAwait(false);
        if (node is not JsonObject children) return [];
        return children.Select(p => p.Key).Order(KeyComparer.Instance).ToArray();
    }

    public async IAsyncEnumerable<FirestoreDocument> QueryAsync(FirestoreQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var document in await RunAsync(query, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return document;
        }
    }

    /// <summary>
    /// Il database filtra lato server solo per chiave senza indici: senza condizioni (o con condizioni sull'id) si leggono
    /// solo i documenti necessari; negli altri casi si legge il nodo e si filtra qui, con le stesse regole di Firestore.
    /// </summary>
    private async Task<IReadOnlyList<FirestoreDocument>> RunAsync(FirestoreQuery query, CancellationToken cancellationToken)
    {
        var byKey = query.Orders.Count == 0 || query.Orders is [{ Field: [FirestoreQuery.DocumentIdField] }];
        var descending = byKey && query.Orders is [{ Descending: true }];
        // Ordinamento per id: si usa l'ordine delle chiavi del database (prima le chiavi numeriche), non quello del testo.
        var clientQuery = byKey ? query with { OrderBy = null } : query;

        if (query.Where is FirestoreComparison { IsDocumentId: true, Operator: "==", Value: string id })
        {
            var single = await GetAsync(query.Collection, id, cancellationToken).ConfigureAwait(false);
            return single is null ? [] : FirestoreEvaluator.Apply([single], clientQuery with { Where = null }).ToArray();
        }

        JsonNode? node;
        if (byKey && query.Where is null && query.Limit is { } limit)
        {
            var count = (query.Offset + limit).ToString(CultureInfo.InvariantCulture);
            node = await GetAsync(query.Collection, cancellationToken, ("orderBy", "\"$key\""), (descending ? "limitToLast" : "limitToFirst", count)).ConfigureAwait(false);
        }
        else node = await GetAsync(query.Collection, cancellationToken).ConfigureAwait(false);

        var documents = Documents(query.Collection, node);
        if (descending) documents.Reverse();
        return FirestoreEvaluator.Apply(documents, clientQuery).ToArray();
    }

    private static List<FirestoreDocument> Documents(string collection, JsonNode? node)
    {
        if (node is not JsonObject children) return [];
        return children.OrderBy(p => p.Key, KeyComparer.Instance)
            .Select(p => Document(collection, p.Key, p.Value))
            .ToList();
    }

    private static FirestoreDocument Document(string collection, string key, JsonNode? value)
    {
        var parsed = value is null ? null : FirestoreValues.FromJson(value.ToJsonString());
        var fields = parsed as IReadOnlyDictionary<string, object?> ?? new Dictionary<string, object?> { [ValueField] = parsed };
        return new FirestoreDocument(key, $"{collection.Trim('/')}/{key}", fields);
    }

    public async Task<long> CountAsync(FirestoreQuery query, CancellationToken cancellationToken)
    {
        if (query.Where is null)
        {
            var node = await GetAsync(query.Collection, cancellationToken, ("shallow", "true")).ConfigureAwait(false);
            return node is JsonObject children ? children.Count : 0;
        }
        return (await RunAsync(query with { Limit = null, Offset = 0, OrderBy = null }, cancellationToken).ConfigureAwait(false)).Count;
    }

    public async Task<FirestoreDocument?> GetAsync(string collection, string id, CancellationToken cancellationToken)
    {
        var node = await GetAsync($"{collection.Trim('/')}/{id}", cancellationToken).ConfigureAwait(false);
        return node is null ? null : Document(collection, id, node);
    }

    // ───────────────────────── Scrittura ─────────────────────────

    public async Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<FirestoreWrite> writes, CancellationToken cancellationToken)
    {
        if (writes.Count == 0) return [];
        var created = new List<string>();
        var updates = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var write in writes)
        {
            var collection = write.Collection.Trim('/');
            switch (write)
            {
                case FirestoreCreate create:
                    var id = create.Id ?? PushId.Next();
                    if (create.Id is not null && !create.Overwrite
                        && await GetAsync($"{collection}/{id}", cancellationToken, ("shallow", "true")).ConfigureAwait(false) is not null)
                        throw new InvalidOperationException($"Il nodo «{collection}/{id}» esiste già.");
                    var values = create.Fields.Where(p => p.Value is not null).ToArray();
                    if (values.Length == 0)
                        throw new InvalidOperationException("Il Realtime Database non salva nodi vuoti: compila almeno un campo oltre a __id.");
                    Put(updates, $"{collection}/{id}", values is [{ Key: ValueField } only]
                        ? ToNode(only.Value)
                        : new JsonObject(values.Where(p => p.Key != ValueField).Select(p => KeyValuePair.Create(p.Key, ToNode(p.Value)))));
                    created.Add(id);
                    break;
                case FirestoreUpdateWrite update:
                    foreach (var (path, value) in update.Fields)
                        Put(updates, path is [ValueField] ? $"{collection}/{update.Id}" : $"{collection}/{update.Id}/{string.Join("/", path)}", ToNode(value));
                    break;
                case FirestoreDeleteWrite delete:
                    Put(updates, $"{collection}/{delete.Id}", null);
                    break;
            }
        }
        await SendAsync(HttpMethod.Patch, Url(null), new JsonObject(updates.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))), cancellationToken).ConfigureAwait(false);
        return created;
    }

    /// <summary>
    /// Un aggiornamento multi-percorso non accetta percorsi annidati tra loro: un percorso dentro uno già presente
    /// si applica all'oggetto di quel percorso, uno che contiene percorsi già presenti li sostituisce.
    /// </summary>
    public static void Put(Dictionary<string, JsonNode?> updates, string path, JsonNode? value)
    {
        foreach (var inner in updates.Keys.Where(key => key.StartsWith(path + "/", StringComparison.Ordinal)).ToArray()) updates.Remove(inner);
        var parent = updates.Keys.FirstOrDefault(key => path.StartsWith(key + "/", StringComparison.Ordinal));
        if (parent is null) { updates[path] = value; return; }
        if (updates[parent] is not JsonObject root) { updates[parent] = root = new JsonObject(); }
        var parts = path[(parent.Length + 1)..].Split('/');
        var target = root;
        foreach (var part in parts[..^1])
        {
            if (target[part] is not JsonObject next) target[part] = next = new JsonObject();
            target = next;
        }
        if (value is null) target.Remove(parts[^1]);
        else target[parts[^1]] = value;
    }

    /// <summary>Valori → JSON del Realtime Database (date come testo ISO 8601, punti come oggetto latitude/longitude).</summary>
    private static JsonNode? ToNode(object? value) => value is null ? null : JsonNode.Parse(FirestoreValues.ToJson(value));

    /// <summary>Il database risponde da un'altra regione: <see cref="Url"/> è l'indirizzo da usare.</summary>
    public sealed class RegionRedirectException(Uri url, string message) : InvalidOperationException(
        $"Il Realtime Database è in un'altra regione: usa l'URL {url.GetLeftPart(UriPartial.Authority)} ({message})")
    {
        public Uri Url { get; } = url;
    }

    /// <summary>Ordine delle chiavi del Realtime Database: prima quelle che sono numeri interi (in ordine numerico), poi le altre come testo.</summary>
    public sealed class KeyComparer : IComparer<string>
    {
        public static readonly KeyComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            var xNumber = int.TryParse(x, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var left) && left.ToString(CultureInfo.InvariantCulture) == x;
            var yNumber = int.TryParse(y, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var right) && right.ToString(CultureInfo.InvariantCulture) == y;
            if (xNumber && yNumber) return left.CompareTo(right);
            if (xNumber != yNumber) return xNumber ? -1 : 1;
            return string.CompareOrdinal(x, y);
        }
    }

    /// <summary>Chiavi automatiche come quelle di push() dell'SDK Firebase: ordinate per data di creazione.</summary>
    public static class PushId
    {
        private const string Alphabet = "-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";
        private static readonly object Gate = new();
        private static long _lastTime;
        private static readonly int[] LastRandom = new int[12];

        public static string Next()
        {
            lock (Gate)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var duplicate = now == _lastTime;
                _lastTime = now;
                var chars = new char[20];
                for (var i = 7; i >= 0; i--) { chars[i] = Alphabet[(int)(now % 64)]; now /= 64; }
                if (!duplicate) for (var i = 0; i < 12; i++) LastRandom[i] = RandomNumberGenerator.GetInt32(64);
                else
                {
                    var i = 11;
                    for (; i >= 0 && LastRandom[i] == 63; i--) LastRandom[i] = 0;
                    if (i >= 0) LastRandom[i]++;
                }
                for (var i = 0; i < 12; i++) chars[8 + i] = Alphabet[LastRandom[i]];
                return new string(chars);
            }
        }
    }
}
