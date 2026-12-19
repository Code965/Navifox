using System.Globalization;
using System.Text;

namespace Navifox.Dialects.Firestore;

/// <summary>Istruzione SQL tradotta per Firestore.</summary>
public abstract record FirestoreStatement;

/// <summary>SELECT: colonne (null = tutte, «*»), query, oppure solo il conteggio (SELECT COUNT(*)).</summary>
public sealed record FirestoreSelect(IReadOnlyList<IReadOnlyList<string>>? Columns, FirestoreQuery Query, bool CountOnly) : FirestoreStatement
{
    /// <summary>SELECT DISTINCT: righe uguali eliminate da Navifox dopo la lettura.</summary>
    public bool Distinct { get; init; }
}

public sealed record FirestoreInsert(string Collection, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows) : FirestoreStatement
{
    /// <summary>REPLACE INTO / INSERT OR REPLACE INTO: sovrascrive i documenti con lo stesso id.</summary>
    public bool Replace { get; init; }
}

public sealed record FirestoreUpdate(string Collection, IReadOnlyList<KeyValuePair<IReadOnlyList<string>, object?>> Assignments, FirestoreCondition Where) : FirestoreStatement;

public sealed record FirestoreDelete(string Collection, FirestoreCondition Where) : FirestoreStatement;

/// <summary>SHOW COLLECTIONS [IN `percorso/documento`]: elenco delle collezioni o sottocollezioni.</summary>
public sealed record FirestoreShowCollections(string? DocumentPath) : FirestoreStatement;

/// <summary>
/// SQL ridotto per Firestore, pensato per l'editor e per le modifiche della griglia:
/// <code>
/// SELECT * | campo, a.b | COUNT(*) FROM `collezione` [WHERE …] [ORDER BY campo [ASC|DESC], …] [LIMIT n] [OFFSET n]
/// INSERT INTO `collezione` (`__id`, campo, …) VALUES (…), (…)
/// UPDATE `collezione` SET campo = valore, … WHERE …
/// DELETE FROM `collezione` WHERE …
/// SHOW COLLECTIONS [IN `collezione/id`]
/// </code>
/// Condizioni: = != &lt;&gt; &lt; &lt;= &gt; &gt;=, IN (…), NOT IN (…), IS [NOT] NULL, LIKE 'prefisso%', ARRAY_CONTAINS(campo, v),
/// ARRAY_CONTAINS_ANY(campo, (…)), AND, OR, parentesi. Valori: 'testo', numeri, TRUE/FALSE, NULL, TIMESTAMP '…',
/// JSON '…' (mappe e array), GEOPOINT(lat, lng), REF 'collezione/id', BYTES 'base64'.
/// La colonna <c>__id</c> è l'id del documento; un nome qualificato (`schema`.`collezione`) usa l'ultima parte.
/// </summary>
public static class FirestoreSql
{
    private enum TokenKind { Word, Quoted, String, Number, Symbol, End }
    private sealed record Token(TokenKind Kind, string Text, int Position);

    public static FirestoreStatement Parse(string sql)
    {
        var parser = new Parser(Tokenize(sql));
        var statement = parser.Statement();
        parser.Accept(";");
        parser.ExpectEnd();
        return statement;
    }

    /// <summary>Divide uno script nelle istruzioni (punto e virgola fuori da stringhe, identificatori e commenti).</summary>
    public static IEnumerable<string> Split(string script)
    {
        var current = new StringBuilder();
        for (var i = 0; i < script.Length; i++)
        {
            var c = script[i];
            if (c is '\'' or '"' or '`')
            {
                var end = i + 1;
                while (end < script.Length)
                {
                    if (script[end] == c)
                    {
                        if (end + 1 < script.Length && script[end + 1] == c) { end += 2; continue; }
                        break;
                    }
                    end++;
                }
                current.Append(script, i, Math.Min(end + 1, script.Length) - i);
                i = end;
                continue;
            }
            if (c == '-' && i + 1 < script.Length && script[i + 1] == '-')
            {
                var end = script.IndexOf('\n', i);
                if (end < 0) end = script.Length;
                current.Append(script, i, end - i);
                i = end - 1;
                continue;
            }
            if (c == ';')
            {
                if (current.ToString().Trim() is { Length: > 0 } statement && !IsOnlyComments(statement)) yield return statement;
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        if (current.ToString().Trim() is { Length: > 0 } last && !IsOnlyComments(last)) yield return last;
    }

    private static bool IsOnlyComments(string text) =>
        text.Split('\n').All(line => line.Trim() is var t && (t.Length == 0 || t.StartsWith("--", StringComparison.Ordinal)));

    public static string QuoteIdentifier(string identifier) => "`" + identifier.Replace("`", "``") + "`";

    public static string FormatLiteral(object? value) => FirestoreValues.Normalize(value) switch
    {
        null => "NULL",
        string text => Quote(text),
        bool flag => flag ? "TRUE" : "FALSE",
        long number => number.ToString(CultureInfo.InvariantCulture),
        double number when double.IsFinite(number) => number.ToString("R", CultureInfo.InvariantCulture) is var t && (t.Contains('.') || t.Contains('E')) ? t : t + ".0",
        double => "NULL",
        DateTime date => "TIMESTAMP " + Quote(date.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)),
        byte[] bytes => "BYTES " + Quote(Convert.ToBase64String(bytes)),
        FirestoreGeoPoint point => $"GEOPOINT({point.Latitude.ToString("R", CultureInfo.InvariantCulture)}, {point.Longitude.ToString("R", CultureInfo.InvariantCulture)})",
        FirestoreReference reference => "REF " + Quote(reference.Path),
        IReadOnlyDictionary<string, object?> or IReadOnlyList<object?> => "JSON " + Quote(FirestoreValues.ToJson(value)),
        var other => Quote(Convert.ToString(other, CultureInfo.InvariantCulture) ?? string.Empty),
    };

    private static string Quote(string text) => "'" + text.Replace("'", "''") + "'";

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') { while (i < sql.Length && sql[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
                continue;
            }
            var start = i;
            if (c is '\'' or '`' or '"' or '[')
            {
                var close = c == '[' ? ']' : c;
                var text = new StringBuilder();
                i++;
                while (true)
                {
                    if (i >= sql.Length) throw Error(start, c == '\'' ? "Stringa non chiusa." : "Nome non chiuso.");
                    if (sql[i] == close)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == close && close != ']') { text.Append(close); i += 2; continue; }
                        i++;
                        break;
                    }
                    text.Append(sql[i++]);
                }
                tokens.Add(new Token(c == '\'' ? TokenKind.String : TokenKind.Quoted, text.ToString(), start));
                continue;
            }
            if (char.IsDigit(c) || (c is '-' or '.' && i + 1 < sql.Length && char.IsDigit(sql[i + 1]) && (c == '.' || PreviousAllowsSign(tokens))))
            {
                i++;
                while (i < sql.Length && (char.IsDigit(sql[i]) || sql[i] == '.' || ((sql[i] is 'e' or 'E') && i + 1 < sql.Length && (char.IsDigit(sql[i + 1]) || sql[i + 1] is '-' or '+'))
                       || (sql[i] is '-' or '+' && sql[i - 1] is 'e' or 'E'))) i++;
                tokens.Add(new Token(TokenKind.Number, sql[start..i], start));
                continue;
            }
            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$')) i++;
                tokens.Add(new Token(TokenKind.Word, sql[start..i], start));
                continue;
            }
            var two = i + 1 < sql.Length ? sql.Substring(i, 2) : null;
            if (two is "<=" or ">=" or "<>" or "!=" or "==")
            {
                tokens.Add(new Token(TokenKind.Symbol, two == "==" ? "=" : two, start));
                i += 2;
                continue;
            }
            if ("(),.=<>*;/".Contains(c))
            {
                tokens.Add(new Token(TokenKind.Symbol, c.ToString(), start));
                i++;
                continue;
            }
            throw Error(start, $"Carattere non previsto «{c}».");
        }
        tokens.Add(new Token(TokenKind.End, string.Empty, sql.Length));
        return tokens;
    }

    // Un segno meno fa parte del numero solo dove ci si aspetta un valore (dopo un operatore, una virgola o una parentesi).
    private static bool PreviousAllowsSign(List<Token> tokens) =>
        tokens.Count == 0 || tokens[^1] is { Kind: TokenKind.Symbol, Text: not ")" } || tokens[^1] is { Kind: TokenKind.Word } word && IsKeyword(word.Text);

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "IS", "NULL", "LIKE", "ORDER", "BY", "ASC", "DESC", "LIMIT", "OFFSET",
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "TRUE", "FALSE", "SHOW", "COLLECTIONS", "COUNT", "TOP", "DISTINCT", "REPLACE",
    };

    private static bool IsKeyword(string word) => Keywords.Contains(word);

    private static FormatException Error(int position, string message) => new($"{message} (posizione {position + 1})");

    private sealed class Parser(List<Token> tokens)
    {
        private int _index;
        private Token Current => tokens[_index];
        private Token Next() => tokens[_index++];

        private bool IsWord(string word, int offset = 0) =>
            _index + offset < tokens.Count && tokens[_index + offset] is { Kind: TokenKind.Word } t && t.Text.Equals(word, StringComparison.OrdinalIgnoreCase);

        private bool IsSymbol(string symbol) => Current is { Kind: TokenKind.Symbol } t && t.Text == symbol;

        public bool Accept(string symbolOrWord)
        {
            if (IsSymbol(symbolOrWord) || (char.IsLetter(symbolOrWord[0]) && IsWord(symbolOrWord))) { _index++; return true; }
            return false;
        }

        private void Expect(string symbolOrWord)
        {
            if (!Accept(symbolOrWord)) throw Error(Current.Position, $"Atteso «{symbolOrWord}»{Found()}.");
        }

        private string Found() => Current.Kind == TokenKind.End ? " ma l'istruzione è finita" : $" invece di «{Current.Text}»";

        public void ExpectEnd()
        {
            if (Current.Kind != TokenKind.End) throw Error(Current.Position, $"Testo non previsto «{Current.Text}»: Firestore accetta una sola istruzione alla volta.");
        }

        public FirestoreStatement Statement()
        {
            if (Accept("SELECT")) return Select();
            if (Accept("REPLACE")) return Insert() with { Replace = true };
            if (Accept("INSERT"))
            {
                if (Accept("OR")) { Expect("REPLACE"); return Insert() with { Replace = true }; }
                return Insert();
            }
            if (Accept("UPDATE")) return Update();
            if (Accept("DELETE")) return Delete();
            if (Accept("SHOW"))
            {
                Expect("COLLECTIONS");
                return new FirestoreShowCollections(Accept("IN") || Accept("FROM") ? Name() : null);
            }
            throw Error(Current.Position, "Firestore accetta SELECT, INSERT, UPDATE, DELETE e SHOW COLLECTIONS.");
        }

        private FirestoreSelect Select()
        {
            int? top = null;
            var distinct = Accept("DISTINCT");
            if (Accept("TOP")) top = Integer();
            List<IReadOnlyList<string>>? columns = null;
            var countOnly = false;
            if (Accept("*")) { }
            else if (IsWord("COUNT") && tokens[_index + 1] is { Kind: TokenKind.Symbol, Text: "(" })
            {
                _index += 2;
                if (!Accept("*")) FieldPath();
                Expect(")");
                if (Accept("AS")) Next();
                countOnly = true;
            }
            else
            {
                columns = [];
                do
                {
                    columns.Add(FieldPath());
                    if (Accept("AS")) throw Error(Current.Position, "Firestore non supporta gli alias (AS).");
                } while (Accept(","));
            }
            Expect("FROM");
            var collection = Name();
            FirestoreCondition? where = Accept("WHERE") ? Condition() : null;
            var orders = new List<FirestoreOrder>();
            if (Accept("ORDER"))
            {
                Expect("BY");
                do
                {
                    var field = FieldPath();
                    var descending = Accept("DESC");
                    if (!descending) Accept("ASC");
                    orders.Add(new FirestoreOrder(field, descending));
                } while (Accept(","));
            }
            int? limit = top;
            var offset = 0;
            while (true)
            {
                if (Accept("LIMIT"))
                {
                    var first = Integer();
                    if (Accept(",")) { offset = first; limit = Integer(); } // LIMIT offset, n (stile MySQL)
                    else limit = first;
                }
                else if (Accept("OFFSET")) { offset = Integer(); Accept("ROWS"); }
                else if (IsWord("FETCH"))
                {
                    _index++;
                    if (!Accept("FIRST")) Expect("NEXT");
                    limit = Integer();
                    if (!Accept("ROWS")) Accept("ROW");
                    Expect("ONLY");
                }
                else break;
            }
            return new FirestoreSelect(columns, new FirestoreQuery(collection, where, orders, limit, offset), countOnly) { Distinct = distinct };
        }

        private FirestoreInsert Insert()
        {
            Expect("INTO");
            var collection = Name();
            var columns = new List<string>();
            if (Accept("("))
            {
                if (!IsSymbol(")"))
                    do
                    {
                        var path = FieldPath();
                        if (path.Count != 1) throw Error(Current.Position, "In INSERT indica solo campi di primo livello: per i campi annidati usa JSON '{…}'.");
                        columns.Add(path[0]);
                    } while (Accept(","));
                Expect(")");
            }
            if (columns.Count == 0 && Accept("DEFAULT")) { Expect("VALUES"); return new FirestoreInsert(collection, columns, [[]]); }
            Expect("VALUES");
            var rows = new List<IReadOnlyList<object?>>();
            do
            {
                Expect("(");
                var row = new List<object?>();
                if (!IsSymbol(")")) do row.Add(Value()); while (Accept(","));
                Expect(")");
                if (row.Count != columns.Count) throw Error(Current.Position, $"La riga ha {row.Count} valori ma i campi sono {columns.Count}.");
                rows.Add(row);
            } while (Accept(","));
            return new FirestoreInsert(collection, columns, rows);
        }

        private FirestoreUpdate Update()
        {
            var collection = Name();
            Expect("SET");
            var assignments = new List<KeyValuePair<IReadOnlyList<string>, object?>>();
            do
            {
                var field = FieldPath();
                if (field is [FirestoreQuery.DocumentIdField]) throw Error(Current.Position, "L'id del documento (__id) non si può modificare: crea un nuovo documento e cancella il vecchio.");
                Expect("=");
                assignments.Add(KeyValuePair.Create(field, Value()));
            } while (Accept(","));
            if (!Accept("WHERE")) throw Error(Current.Position, "UPDATE senza WHERE: indica quali documenti modificare (es. WHERE `__id` = '…').");
            return new FirestoreUpdate(collection, assignments, Condition());
        }

        private FirestoreDelete Delete()
        {
            Expect("FROM");
            var collection = Name();
            if (!Accept("WHERE")) throw Error(Current.Position, "DELETE senza WHERE: indica quali documenti cancellare (es. WHERE `__id` = '…').");
            return new FirestoreDelete(collection, Condition());
        }

        private int Integer()
        {
            var token = Next();
            if (token.Kind != TokenKind.Number || !int.TryParse(token.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0)
                throw Error(token.Position, "Atteso un numero intero.");
            return value;
        }

        /// <summary>Nome della collezione: un percorso tra apici inversi (`a/id/b`) o parole separate da «/»; `schema`.`tabella` → tabella.</summary>
        private string Name()
        {
            var parts = new List<string> { Segment() };
            while (Accept(".")) parts.Add(Segment());
            var name = parts.Count > 1 ? string.Join(".", parts.Skip(1)) : parts[0];
            name = name.Trim('/');
            if (name.Length == 0) throw Error(Current.Position, "Indica il nome della collezione.");
            return name;
        }

        private string Segment()
        {
            var text = new StringBuilder(Part());
            // Percorso di sottocollezione anche senza apici: clienti/abc/ordini.
            while (Accept("/")) text.Append('/').Append(Part());
            return text.ToString();
        }

        private string Part()
        {
            var token = Current;
            if (token.Kind is TokenKind.Quoted or TokenKind.Word or TokenKind.Number) { _index++; return token.Text; }
            throw Error(token.Position, $"Atteso un nome{Found()}.");
        }

        private IReadOnlyList<string> FieldPath()
        {
            var path = new List<string>();
            do
            {
                var token = Next();
                if (token.Kind is TokenKind.Quoted or TokenKind.Word && !(token.Kind == TokenKind.Word && IsKeyword(token.Text) && path.Count == 0 && token.Text.ToUpperInvariant() is "FROM" or "WHERE"))
                    path.Add(token.Text);
                else throw Error(token.Position, $"Atteso un campo invece di «{token.Text}».");
            } while (Accept("."));
            return path;
        }

        private FirestoreCondition Condition()
        {
            var parts = new List<FirestoreCondition> { AndCondition() };
            while (Accept("OR")) parts.Add(AndCondition());
            return parts.Count == 1 ? parts[0] : new FirestoreOr(parts);
        }

        private FirestoreCondition AndCondition()
        {
            var parts = new List<FirestoreCondition> { Primary() };
            while (Accept("AND")) parts.Add(Primary());
            return parts.Count == 1 ? parts[0] : new FirestoreAnd(parts);
        }

        private FirestoreCondition Primary()
        {
            if (Accept("("))
            {
                var inner = Condition();
                Expect(")");
                return inner;
            }
            if (Accept("NOT"))
            {
                if (Accept("(")) throw Error(Current.Position, "Firestore non supporta NOT davanti a una condizione: usa != o NOT IN.");
                throw Error(Current.Position, "Firestore non supporta NOT qui: usa != o NOT IN.");
            }
            if ((IsWord("ARRAY_CONTAINS") || IsWord("ARRAY_CONTAINS_ANY")) && tokens[_index + 1] is { Text: "(" })
            {
                var any = Next().Text.Equals("ARRAY_CONTAINS_ANY", StringComparison.OrdinalIgnoreCase);
                Expect("(");
                var field = FieldPath();
                Expect(",");
                var value = any ? List() : Value();
                Expect(")");
                return new FirestoreComparison(field, any ? "array-contains-any" : "array-contains", value);
            }
            var path = FieldPath();
            if (Accept("IS"))
            {
                var negated = Accept("NOT");
                Expect("NULL");
                return new FirestoreComparison(path, negated ? "is-not-null" : "is-null", null);
            }
            if (Accept("NOT"))
            {
                if (Accept("IN")) return new FirestoreComparison(path, "not-in", List());
                if (Accept("LIKE")) throw Error(Current.Position, "Firestore non supporta NOT LIKE.");
                throw Error(Current.Position, "Dopo NOT è atteso IN.");
            }
            if (Accept("IN")) return new FirestoreComparison(path, "in", List());
            if (Accept("LIKE"))
            {
                var pattern = Value() as string ?? throw Error(Current.Position, "LIKE richiede un testo.");
                return Like(path, pattern);
            }
            if (Accept("BETWEEN"))
            {
                var low = Value();
                Expect("AND");
                var high = Value();
                return new FirestoreAnd([new FirestoreComparison(path, ">=", low), new FirestoreComparison(path, "<=", high)]);
            }
            var op = Next();
            if (op.Kind != TokenKind.Symbol || op.Text is not ("=" or "!=" or "<>" or "<" or "<=" or ">" or ">="))
                throw Error(op.Position, $"Atteso un confronto (=, !=, <, >, IN, LIKE, IS NULL…) invece di «{op.Text}».");
            var right = Value();
            var text = op.Text switch { "=" => "==", "<>" => "!=", var t => t };
            if (right is null && text is "==" or "!=") return new FirestoreComparison(path, text == "==" ? "is-null" : "is-not-null", null);
            return new FirestoreComparison(path, text, right);
        }

        /// <summary>Firestore non cerca dentro i testi: LIKE vale solo con un prefisso fisso ('abc%') o un testo esatto.</summary>
        private FirestoreCondition Like(IReadOnlyList<string> path, string pattern)
        {
            var wildcard = pattern.IndexOfAny(['%', '_']);
            if (wildcard < 0) return new FirestoreComparison(path, "==", pattern);
            if (wildcard == pattern.Length - 1 && pattern[^1] == '%' && wildcard > 0)
            {
                var prefix = pattern[..^1];
                return new FirestoreAnd([new FirestoreComparison(path, ">=", prefix), new FirestoreComparison(path, "<", prefix + "")]);
            }
            throw Error(Current.Position, "Firestore non cerca dentro i testi: con LIKE usa solo un prefisso, es. LIKE 'Ros%'.");
        }

        private IReadOnlyList<object?> List()
        {
            Expect("(");
            var values = new List<object?>();
            if (!IsSymbol(")")) do values.Add(Value()); while (Accept(","));
            Expect(")");
            return values;
        }

        private object? Value()
        {
            var token = Next();
            switch (token.Kind)
            {
                case TokenKind.String:
                    return token.Text;
                case TokenKind.Number:
                    if (long.TryParse(token.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return whole;
                    if (double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return number;
                    throw Error(token.Position, $"Numero non valido «{token.Text}».");
                case TokenKind.Word:
                    switch (token.Text.ToUpperInvariant())
                    {
                        case "NULL": return null;
                        case "TRUE": return true;
                        case "FALSE": return false;
                        case "TIMESTAMP":
                        case "DATETIME":
                        case "DATE":
                            var text = StringValue(token);
                            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
                                ? date : throw Error(token.Position, $"Data non valida «{text}» (usa il formato 2025-01-31T10:00:00Z).");
                        case "JSON":
                            var json = StringValue(token);
                            try { return FirestoreValues.FromJson(json); }
                            catch (System.Text.Json.JsonException error) { throw Error(token.Position, $"JSON non valido: {error.Message}"); }
                        case "REF":
                            return new FirestoreReference(StringValue(token).Trim('/'));
                        case "BYTES":
                            try { return Convert.FromBase64String(StringValue(token)); }
                            catch (FormatException) { throw Error(token.Position, "BYTES richiede un testo base64."); }
                        case "GEOPOINT":
                            Expect("(");
                            var latitude = Convert.ToDouble(Value(), CultureInfo.InvariantCulture);
                            Expect(",");
                            var longitude = Convert.ToDouble(Value(), CultureInfo.InvariantCulture);
                            Expect(")");
                            return new FirestoreGeoPoint(latitude, longitude);
                        case "ARRAY":
                            return List();
                        case "NOW" when IsSymbol("("):
                        case "CURRENT_TIMESTAMP":
                            if (Accept("(")) Expect(")");
                            return DateTime.UtcNow;
                    }
                    break;
            }
            throw Error(token.Position, $"Atteso un valore invece di «{token.Text}» (i testi vanno tra apici: 'testo').");
        }

        private string StringValue(Token keyword)
        {
            var token = Next();
            if (token.Kind != TokenKind.String) throw Error(keyword.Position, $"{keyword.Text.ToUpperInvariant()} richiede un testo tra apici.");
            return token.Text;
        }
    }
}
