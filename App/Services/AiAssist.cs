using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Navifox.Core;
using Navifox.Core.DataGen;
using Navifox.Core.Models;

namespace Navifox.App.Services;

/// <summary>Colonna proposta dall'IA per «Progetta tabella da descrizione».</summary>
public sealed record AiColumnProposal(string Name, string Type, int? Length, int? Decimals, bool NotNull, bool PrimaryKey, bool AutoIncrement, string? Default, string? Comment);

/// <summary>Chiave esterna proposta dall'IA: colonne locali → tabella e colonne referenziate.</summary>
public sealed record AiForeignKeyProposal(IReadOnlyList<string> Columns, string ReferencedTable, IReadOnlyList<string> ReferencedColumns);

public sealed record AiTableProposal(string Name, string? Comment, IReadOnlyList<AiColumnProposal> Columns, IReadOnlyList<AiForeignKeyProposal> ForeignKeys);

/// <summary>Commenti proposti dall'IA: tabella e colonne (solo quelle per cui c'è una proposta).</summary>
public sealed record AiCommentProposal(string? Table, IReadOnlyDictionary<string, string> Columns);

/// <summary>
/// Funzioni IA di Navifox: testi delle richieste e lettura delle risposte strutturate (JSON).
/// Alle richieste vanno nomi e tipi di tabelle e colonne, testo SQL e statistiche del server; mai le righe dei dati.
/// Le proposte non vengono mai applicate da sole: l'utente le vede e le conferma (anteprima, salvataggio, pulsante).
/// </summary>
public static class AiAssist
{
    /// <summary>
    /// Richiesta «silenziosa» per le proposte strutturate (filtro, generatori, mascheramento, abbinamento):
    /// restituisce la risposta, oppure null con il motivo in <paramref name="error"/> (assistente non configurato, interrotto, errore).
    /// </summary>
    public static async Task<(string? Answer, string? Error)> RequestAsync(string prompt, DatabaseKind kind, CancellationToken cancellationToken)
    {
        if (!SqlAssistant.IsConfigured)
            return (null, $"Assistente non configurato: {SqlAssistant.MissingConfiguration(SqlAssistant.Current)}. Apri Strumenti › Opzioni › Assistente SQL.");
        try { return (await Task.Run(() => SqlAssistant.AskAsync(prompt, kind, null, _ => { }, cancellationToken), cancellationToken), null); }
        catch (OperationCanceledException) { return (null, "Richiesta all'assistente interrotta."); }
        catch (Exception exception) { return (null, exception.Message); }
    }

    // ───────────────────────── Richieste testuali (risposta da leggere) ─────────────────────────

    public static string InlineSqlPrompt(string request, string schema, string? editorText) =>
        $"""
        Scrivi la query SQL che realizza questa richiesta: «{request.Trim()}».
        Rispondi SOLO con un unico blocco ```sql``` eseguibile, senza spiegazioni prima o dopo.
        Se la richiesta è ambigua scegli l'interpretazione più comune e indica l'ipotesi in un commento SQL (-- …) dentro il blocco.

        Schema:
        {schema}
        """ + (string.IsNullOrWhiteSpace(editorText) ? string.Empty : $"\n\nAltro testo già presente nell'editor (solo come contesto):\n```sql\n{Truncate(editorText, 6000)}\n```");

    public static string ConvertPrompt(string sql, DatabaseKind from, DatabaseKind to) =>
        $"""
        Converti questo SQL da {SqlAssistant.DialectName(from)} a {SqlAssistant.DialectName(to)}.
        Mantieni lo stesso significato; adatta tipi di dato, funzioni, quoting degli identificatori, paginazione, autoincremento e sintassi specifiche.
        Metti il risultato in un unico blocco ```sql```, poi elenca in breve le differenze o le parti che non hanno un equivalente esatto.

        SQL ({SqlAssistant.DialectName(from)}):
        ```sql
        {sql}
        ```
        """;

    public static string PlanPrompt(string sql, string plan, string schema) =>
        $"""
        Leggi questo piano di esecuzione e spiega in italiano semplice cosa rallenta la query: indica i passaggi più costosi
        (es. «scansione completa di ordini, 2 milioni di righe») e perché. Poi proponi gli indici da creare con le istruzioni CREATE INDEX
        in un unico blocco ```sql``` ed eventualmente una riscrittura più efficiente. Se il piano è già buono, dillo.

        Query:
        ```sql
        {sql}
        ```

        Piano (albero, rientro = passaggio figlio):
        ```
        {Truncate(plan, 20000)}
        ```

        Schema:
        {schema}
        """;

    public static string SlowQueryPrompt(string query, string statistics, string schema) =>
        $"""
        Questa query compare tra le query lente del server. Spiega perché probabilmente è lenta e come velocizzarla:
        indici mancanti (con CREATE INDEX in un unico blocco ```sql```), riscritture, filtri non selettivi, funzioni su colonne indicizzate, N+1.
        Sii concreto e ordina i suggerimenti per impatto.

        Statistiche: {statistics}

        Query:
        ```sql
        {Truncate(query, 12000)}
        ```

        Schema del database:
        {schema}
        """;

    public static string LocksPrompt(string locks, string? deadlock) =>
        $"""
        Spiega in italiano chi blocca chi in queste attese di lock: quale sessione tiene il blocco, quali aspettano, su quale risorsa,
        e se si vede un deadlock. Suggerisci cosa fare subito (es. attendere, terminare una sessione: indica quale e il rischio)
        e come evitarlo in futuro (ordine degli aggiornamenti, transazioni più brevi, indici sulle chiavi esterne, livello di isolamento).

        Attese di lock (sessione in attesa → sessione che blocca):
        {Truncate(locks, 12000)}
        """ + (string.IsNullOrWhiteSpace(deadlock) ? string.Empty : $"\n\nUltimo deadlock registrato dal server:\n```\n{Truncate(deadlock, 12000)}\n```");

    public static string TableReviewPrompt(string table, string design, string schema) =>
        $"""
        Fai una revisione della struttura della tabella «{table}». Cerca in particolare:
        - chiavi esterne mancanti (colonne *_id o simili che puntano ad altre tabelle dello schema senza vincolo);
        - colonne usate per relazioni o ricerche senza indice;
        - tipi di dato poco adatti (importi in float, date in testo, lunghezze eccessive, booleani come stringhe…);
        - chiave primaria assente o discutibile, NULL ammessi dove non dovrebbero, indici duplicati o ridondanti.
        Elenca i problemi in ordine di importanza con una riga di motivazione ciascuno, poi metti tutte le correzioni proposte
        (ALTER TABLE, CREATE INDEX) in un unico blocco ```sql```. Le istruzioni non verranno eseguite automaticamente.

        Tabella:
        {design}

        Resto dello schema (per le relazioni):
        {schema}
        """;

    public static string ExplainDatabasePrompt(string database, string schema) =>
        $"""
        Spiega questo database a chi lo apre per la prima volta: di cosa si occupa, le aree funzionali (es. anagrafiche, ordini, fatturazione)
        con le tabelle principali di ciascuna, le relazioni importanti e le tabelle di servizio o di collegamento.
        Chiudi con 3-5 query di esempio utili per orientarsi, in un unico blocco ```sql```.

        Database: {database}

        Schema:
        {schema}
        """;

    // ───────────────────────── Richieste strutturate (risposta JSON) ─────────────────────────

    public static string DesignTablePrompt(string description, DatabaseKind kind, IReadOnlyList<string> dataTypes, string schema) =>
        $$"""
        Progetta una tabella {{SqlAssistant.DialectName(kind)}} per questa descrizione: «{{description.Trim()}}».
        Usa nomi in minuscolo con underscore, una chiave primaria, NOT NULL dove ha senso, tipi adatti (importi in decimal, date in date/datetime).
        Tipi disponibili: {{string.Join(", ", dataTypes.Take(80))}}.
        Se una colonna fa riferimento a una tabella esistente dello schema, aggiungi la chiave esterna.
        Rispondi SOLO con un blocco ```json``` in questo formato:
        {"name":"nome_tabella","comment":"descrizione breve","columns":[{"name":"id","type":"int","length":null,"decimals":null,"notNull":true,"primaryKey":true,"autoIncrement":true,"default":null,"comment":"Identificativo"}],
         "foreignKeys":[{"columns":["cliente_id"],"referencedTable":"clienti","referencedColumns":["id"]}]}
        "default" è un'espressione SQL (es. 'attivo', 0, CURRENT_TIMESTAMP) oppure null.

        Tabelle già presenti:
        {{schema}}
        """;

    public static string CommentsPrompt(string table, string design, string schema) =>
        $$$"""
        Proponi commenti brevi e chiari in italiano per la tabella «{{{table}}}» e per le sue colonne, deducendoli da nomi, tipi e relazioni.
        Non inventare significati che non si possono dedurre: in quel caso ometti la colonna.
        Rispondi SOLO con un blocco ```json``` in questo formato: {"table":"commento della tabella","columns":{"nome_colonna":"commento"}}

        Tabella:
        {{{design}}}

        Resto dello schema:
        {{{schema}}}
        """;

    public static string FilterPrompt(string request, IReadOnlyList<ColumnInfo> columns, string table, DatabaseKind kind) =>
        $$"""
        Scrivi la condizione WHERE ({{SqlAssistant.DialectName(kind)}}) per filtrare la tabella «{{table}}» secondo questa richiesta: «{{request.Trim()}}».
        Usa solo queste colonne: {{string.Join(", ", columns.Select(c => $"{c.Name} {c.DataType}"))}}.
        Data di oggi: {{DateTime.Today:yyyy-MM-dd}}. Niente punto e virgola, niente istruzioni diverse da una condizione.
        Rispondi SOLO con un blocco ```json``` in questo formato: {"where":"condizione senza la parola WHERE","spiegazione":"una riga"}
        """;

    public static string GeneratorPrompt(string table, IEnumerable<(string Name, string Type)> columns) =>
        $$"""
        Per generare dati di prova realistici (italiani) nella tabella «{{table}}», scegli per ogni colonna il generatore più adatto tra questi:
        {{string.Join(", ", Enum.GetNames<FakeKind>())}}.
        Indicazioni: Skip = lascia il valore predefinito; Sequence per chiavi numeriche non automatiche; ForeignKey per colonne che puntano ad altre tabelle;
        Price per importi; BirthDate per date di nascita; Enum per elenchi di valori.
        Colonne: {{string.Join(", ", columns.Select(c => $"{c.Name} ({c.Type})"))}}.
        Rispondi SOLO con un blocco ```json``` in questo formato: {"nome_colonna":"Email"}
        """;

    public static string SensitivePrompt(IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>> tables) =>
        $$$"""
        Individua le colonne che contengono dati personali o sensibili da mascherare prima di copiare il database
        (nomi, email, telefoni, indirizzi, codici fiscali, partite IVA, IBAN, date di nascita, nomi utente, password, ragioni sociali, note libere su persone).
        Per ognuna scegli il tipo di valore sostitutivo tra: {{{string.Join(", ", Enum.GetValues<FakeKind>().Where(k => k is not (FakeKind.Skip or FakeKind.Null or FakeKind.Sequence or FakeKind.ForeignKey)))}}}.
        Non includere chiavi primarie, chiavi esterne, importi, date di sistema o codici tecnici.
        Rispondi SOLO con un blocco ```json``` in questo formato: {"tabella":{"colonna":"Email"}}

        Tabelle:
        {{{string.Join("\n", tables.Select(t => $"{t.Key}({string.Join(", ", t.Value.Select(c => $"{c.Name} {c.DataType}"))})"))}}}
        """;

    public static string ImportMappingPrompt(string table, IEnumerable<ColumnInfo> targets, IEnumerable<string> sourceFields) =>
        $$"""
        Associa i campi del file da importare alle colonne della tabella «{{table}}», anche quando i nomi non coincidono
        (sinonimi, abbreviazioni, altre lingue: es. «E-mail address» → email, «Rag. sociale» → ragione_sociale).
        Lascia fuori le colonne senza un campo corrispondente sensato; ogni campo del file al massimo una volta.
        Colonne della tabella: {{string.Join(", ", targets.Select(c => $"{c.Name} {c.DataType}"))}}.
        Campi del file: {{string.Join(", ", sourceFields.Select(f => $"«{f}»"))}}.
        Rispondi SOLO con un blocco ```json``` in questo formato: {"colonna_tabella":"campo del file"}
        """;

    // ───────────────────────── Lettura delle risposte ─────────────────────────

    /// <summary>Primo oggetto JSON della risposta (blocco ```json``` o testo tra la prima «{» e l'ultima «}»).</summary>
    public static JsonObject? ExtractJson(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return null;
        var text = answer;
        var fence = Regex.Match(answer, "```(?:json)?\\s*\\n(.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (fence.Success) text = fence.Groups[1].Value;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try { return JsonNode.Parse(text[start..(end + 1)], documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static readonly Regex Forbidden = new(@"\b(insert|update|delete|drop|alter|truncate|create|grant|revoke|merge|exec|execute|call|into|sleep|benchmark|pg_sleep|waitfor)\b|;|--|/\*", RegexOptions.IgnoreCase);

    /// <summary>Condizione WHERE proposta; null se manca o contiene altro oltre a una condizione (istruzioni, commenti, «;»).</summary>
    public static string? ParseWhere(string? answer)
    {
        var where = ExtractJson(answer)?["where"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrEmpty(where)) return null;
        if (where.StartsWith("WHERE ", StringComparison.OrdinalIgnoreCase)) where = where[6..].Trim();
        // Le parole vietate dentro le stringhe ('delete' come valore) sono ammesse: si controlla il testo senza i letterali.
        var withoutLiterals = Regex.Replace(where, "'(?:[^']|'')*'", "''");
        return where.Length == 0 || Forbidden.IsMatch(withoutLiterals) ? null : where;
    }

    /// <summary>Generatori proposti, solo per colonne esistenti e nomi validi.</summary>
    public static Dictionary<string, FakeKind> ParseKinds(string? answer, IEnumerable<string> columns)
    {
        var known = columns.ToDictionary(c => c, c => c, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, FakeKind>(StringComparer.Ordinal);
        if (ExtractJson(answer) is not { } json) return result;
        foreach (var (name, value) in json)
            if (known.TryGetValue(name, out var column) && TryKind(value, out var kind)) result[column] = kind;
        return result;
    }

    /// <summary>Colonne sensibili per tabella; si scartano tabelle e colonne sconosciute e i tipi non sostitutivi.</summary>
    public static Dictionary<string, Dictionary<string, FakeKind>> ParseSensitive(string? answer, IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>> tables)
    {
        var result = new Dictionary<string, Dictionary<string, FakeKind>>(StringComparer.Ordinal);
        if (ExtractJson(answer) is not { } json) return result;
        foreach (var (tableName, node) in json)
        {
            var table = tables.Keys.FirstOrDefault(t => string.Equals(t, tableName, StringComparison.OrdinalIgnoreCase));
            if (table is null || node is not JsonObject columns) continue;
            var available = tables[table];
            foreach (var (columnName, value) in columns)
            {
                var column = available.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
                if (column is null || column.IsPrimaryKey || !TryKind(value, out var kind) || kind is FakeKind.Skip or FakeKind.Null or FakeKind.Sequence or FakeKind.ForeignKey) continue;
                (result.TryGetValue(table, out var map) ? map : result[table] = new Dictionary<string, FakeKind>(StringComparer.Ordinal))[column.Name] = kind;
            }
        }
        return result;
    }

    /// <summary>Associazioni colonna → campo del file; solo nomi esistenti e ogni campo una volta sola.</summary>
    public static Dictionary<string, string> ParseMapping(string? answer, IEnumerable<string> targets, IEnumerable<string> sources)
    {
        var targetNames = targets.ToArray();
        var sourceNames = sources.ToArray();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ExtractJson(answer) is not { } json) return result;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (targetName, value) in json)
        {
            var target = targetNames.FirstOrDefault(t => string.Equals(t, targetName, StringComparison.OrdinalIgnoreCase));
            var wanted = value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var source = wanted is null ? null : sourceNames.FirstOrDefault(f => f == wanted) ?? sourceNames.FirstOrDefault(f => string.Equals(f.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase));
            if (target is null || source is null || !used.Add(source)) continue;
            result[target] = source;
        }
        return result;
    }

    public static AiTableProposal? ParseTableDesign(string? answer)
    {
        if (ExtractJson(answer) is not { } json || json["columns"] is not JsonArray columns) return null;
        var parsed = new List<AiColumnProposal>();
        foreach (var node in columns.OfType<JsonObject>())
        {
            var name = Text(node["name"]);
            var type = Text(node["type"]);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type)) continue;
            if (parsed.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
            // Tipo scritto come «varchar(100)» o «decimal(10,2)»: lunghezza e decimali si separano.
            var (baseType, length, decimals) = SplitType(type.Trim());
            parsed.Add(new AiColumnProposal(name.Trim(), baseType, Number(node["length"]) ?? length, Number(node["decimals"]) ?? decimals,
                Flag(node["notNull"]), Flag(node["primaryKey"]), Flag(node["autoIncrement"]), NullIfEmpty(Text(node["default"])), NullIfEmpty(Text(node["comment"]))));
        }
        if (parsed.Count == 0) return null;
        var keys = new List<AiForeignKeyProposal>();
        if (json["foreignKeys"] is JsonArray fks)
            foreach (var node in fks.OfType<JsonObject>())
            {
                var local = Strings(node["columns"]).Where(c => parsed.Any(p => string.Equals(p.Name, c, StringComparison.OrdinalIgnoreCase))).ToArray();
                var referenced = Strings(node["referencedColumns"]).ToArray();
                var table = Text(node["referencedTable"]);
                if (local.Length == 0 || local.Length != referenced.Length || string.IsNullOrWhiteSpace(table)) continue;
                keys.Add(new AiForeignKeyProposal(local, table.Trim(), referenced));
            }
        var tableName = Text(json["name"]);
        return new AiTableProposal(string.IsNullOrWhiteSpace(tableName) ? "nuova_tabella" : tableName.Trim(), NullIfEmpty(Text(json["comment"])), parsed, keys);
    }

    public static AiCommentProposal ParseComments(string? answer, IEnumerable<string> columns)
    {
        var json = ExtractJson(answer);
        var known = columns.ToArray();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json?["columns"] is JsonObject map)
            foreach (var (name, value) in map)
                if (known.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) is { } column && NullIfEmpty(Text(value)) is { } comment)
                    result[column] = comment;
        return new AiCommentProposal(NullIfEmpty(Text(json?["table"])), result);
    }

    // ───────────────────────── Descrizioni compatte da includere nelle richieste ─────────────────────────

    public static string DescribeDesign(TableDesign design)
    {
        var text = new StringBuilder();
        text.Append("TABLE ").Append(design.Name);
        if (!string.IsNullOrWhiteSpace(design.Comment)) text.Append(" -- ").Append(design.Comment);
        text.AppendLine();
        foreach (var c in design.Columns)
        {
            text.Append("  ").Append(c.Name).Append(' ').Append(c.Type);
            if (c.Length is { } n) text.Append('(').Append(n).Append(c.Decimals is { } d ? $",{d}" : string.Empty).Append(')');
            if (c.KeyOrder > 0) text.Append(" PK");
            if (c.AutoIncrement) text.Append(" AUTO_INCREMENT");
            text.Append(c.NotNull ? " NOT NULL" : " NULL");
            if (c.Default is not null) text.Append(" DEFAULT ").Append(c.Default);
            if (!string.IsNullOrWhiteSpace(c.Comment)) text.Append(" -- ").Append(c.Comment);
            text.AppendLine();
        }
        foreach (var index in design.Indexes) text.AppendLine($"  INDEX {index.Name} {index.Kind} ({string.Join(", ", index.Columns)})");
        foreach (var key in design.ForeignKeys) text.AppendLine($"  FK {key.Name} ({string.Join(", ", key.Columns)}) -> {key.ReferencedTable}({string.Join(", ", key.ReferencedColumns)})");
        if (design.Indexes.Count == 0) text.AppendLine("  (nessun indice oltre alla chiave primaria)");
        if (design.ForeignKeys.Count == 0) text.AppendLine("  (nessuna chiave esterna)");
        return text.ToString();
    }

    public static string DescribePlan(PlanNode root)
    {
        var text = new StringBuilder();
        void Walk(PlanNode node, int depth)
        {
            text.Append(new string(' ', depth * 2)).Append(node.Operation);
            if (!string.IsNullOrWhiteSpace(node.Detail)) text.Append(" — ").Append(node.Detail);
            if (node.Summary.Length > 0) text.Append(" [").Append(node.Summary).Append(']');
            if (node.IsExpensive) text.Append(" (COSTOSO)");
            text.AppendLine();
            foreach (var child in node.Children) Walk(child, depth + 1);
        }
        Walk(root, 0);
        return text.ToString();
    }

    public static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "\n… (troncato)";

    // ───────────────────────── Supporto ─────────────────────────

    private static bool TryKind(JsonNode? value, out FakeKind kind)
    {
        kind = FakeKind.Skip;
        return value is JsonValue v && v.TryGetValue<string>(out var s) && Enum.TryParse(s.Trim(), ignoreCase: true, out kind) && Enum.IsDefined(kind);
    }

    private static string? Text(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString(),
        _ => null
    };

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) || text.Trim() == "null" ? null : text.Trim();

    private static bool Flag(JsonNode? node) => node is JsonValue v && (v.TryGetValue<bool>(out var b) ? b : v.TryGetValue<string>(out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static int? Number(JsonNode? node) => node is JsonValue v
        ? v.TryGetValue<int>(out var n) ? n : v.TryGetValue<double>(out var d) ? (int)d : v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : null
        : null;

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonArray array => array.Select(Text).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()),
        JsonValue v when v.TryGetValue<string>(out var s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        _ => []
    };

    private static (string Type, int? Length, int? Decimals) SplitType(string type)
    {
        var match = Regex.Match(type, @"^([A-Za-z_][A-Za-z0-9_ ]*?)\s*\(\s*(\d+)\s*(?:,\s*(\d+)\s*)?\)$");
        if (!match.Success) return (type, null, null);
        return (match.Groups[1].Value.Trim(), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : null);
    }
}
