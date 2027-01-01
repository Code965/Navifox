using System.Text.RegularExpressions;

namespace Navifox.Core;

/// <summary>Variabile o parametro T-SQL (nome con la chiocciola) e il suo tipo.</summary>
public sealed record TSqlVariable(string Name, string Type);

/// <summary>Analisi leggera del T-SQL per i suggerimenti dell'editor e per l'esecuzione degli script.</summary>
public static class TSqlAnalyzer
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled;

    private static readonly Regex Header = new(@"\b(?:CREATE|ALTER)\s+(?:OR\s+(?:ALTER|REPLACE)\s+)?(?:PROC|PROCEDURE|FUNCTION)\b", Options);
    // «@x AS INT» è ammesso: quell'AS non chiude l'intestazione.
    private static readonly Regex HeaderEnd = new(@"(?<!@\w+\s+)\bAS\b", Options);
    private static readonly Regex Declare = new(@"\bDECLARE\b", Options);
    private static readonly Regex DeclareEnd = new(@";|\b(?:SELECT|SET|EXEC|EXECUTE|IF|ELSE|WHILE|BEGIN|END|INSERT|UPDATE|DELETE|MERGE|RETURN|PRINT|WITH|OPEN|FETCH|DECLARE|THROW|RAISERROR|TRUNCATE|CREATE|DROP|ALTER)\b", Options);
    private static readonly Regex Declarator = new(@"(?<name>@\w+)\s+(?:AS\s+)?(?<type>\w+(?:\s*\.\s*\w+)?(?:\s*\([^()]*\))?)", Options);
    private static readonly Regex AfterVariable = new(@"(?<name>@\w+)\s+(?:AS\s+)?$", Options);
    private static readonly Regex AfterReturns = new(@"\bRETURNS\s+$", Options);
    private static readonly Regex GoLine = new(@"^[ \t]*GO[ \t]*(?:\d+[ \t]*)?\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex Call = new(
        @"\bEXEC(?:UTE)?\s+(?:@\w+\s*=\s*)?(?:(?:\[[^\]]+\]|\w+)\s*\.\s*)*(?<name>\[[^\]]+\]|\w+)\s(?<args>(?:(?!\bEXEC)[^;])*)$", Options);
    private static readonly Regex CallStart = new(@"\bEXEC(?:UTE)?\s+(?:@\w+\s*=\s*)?(?:(?:\[[^\]]+\]|\w+)\s*\.\s*)*$", Options);

    /// <summary>
    /// Stesso testo, stessa lunghezza: stringhe e commenti diventano spazi, gli identificatori quotati diventano «_»,
    /// così le ricerche di parole chiave non trovano falsi positivi.
    /// </summary>
    public static string Mask(string sql)
    {
        var chars = sql.ToCharArray();
        var i = 0;
        void Fill(int from, int to, char with)
        {
            for (var k = from; k < to; k++) if (chars[k] is not ('\n' or '\r')) chars[k] = with;
        }
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            var start = i;
            if (c == '-' && next == '-')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                Fill(start, i, ' ');
            }
            else if (c == '/' && next == '*')
            {
                // In T-SQL i commenti /* */ si possono annidare.
                var depth = 1;
                i += 2;
                while (i < sql.Length && depth > 0)
                {
                    if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/') { depth--; i += 2; }
                    else if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*') { depth++; i += 2; }
                    else i++;
                }
                Fill(start, i, ' ');
            }
            else if (c is '\'' or '"' or '`' or '[')
            {
                var close = c == '[' ? ']' : c;
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] != close) { i++; continue; }
                    if (i + 1 < sql.Length && sql[i + 1] == close) { i += 2; continue; }
                    i++;
                    break;
                }
                Fill(start, i, c == '\'' ? ' ' : '_');
            }
            else i++;
        }
        return new string(chars);
    }

    /// <summary>
    /// Il batch va inviato intero: dichiara variabili (valgono solo nel loro batch) oppure contiene blocchi BEGIN…END, cicli o IF/ELSE,
    /// che non si possono dividere sui punti e virgola.
    /// </summary>
    public static bool NeedsWholeBatch(string batch) => WholeBatch.IsMatch(Mask(batch));

    private static readonly Regex WholeBatch = new(@"\bDECLARE\b|\bWHILE\b|\bBEGIN\b(?!\s+(?:TRAN|TRANSACTION|DISTRIBUTED)\b)|;\s*ELSE\b", Options);

    /// <summary>Parte del testo compresa tra i due «GO» attorno al cursore.</summary>
    public static (int Start, int End) BatchAt(string text, int offset)
    {
        var start = 0;
        foreach (Match go in GoLine.Matches(text))
        {
            if (go.Index >= offset) return (start, go.Index);
            start = go.Index + go.Length;
        }
        return (Math.Min(start, offset), text.Length);
    }

    /// <summary>Parametri della procedura o funzione e variabili dichiarate nel batch in cui si trova il cursore.</summary>
    public static IReadOnlyList<TSqlVariable> Variables(string text, int offset)
    {
        var (start, end) = BatchAt(text, offset);
        var sql = Mask(text[start..end]);
        var raw = text[start..end];
        var found = new List<TSqlVariable>();
        void Add(Match m)
        {
            var type = m.Groups["type"];
            if (found.All(v => !v.Name.Equals(m.Groups["name"].Value, StringComparison.OrdinalIgnoreCase)))
                found.Add(new TSqlVariable(m.Groups["name"].Value, raw.Substring(type.Index, type.Length)));
        }
        foreach (Match header in Header.Matches(sql))
        {
            var from = header.Index + header.Length;
            var close = HeaderEnd.Match(sql, from);
            foreach (Match m in Declarator.Matches(sql[..(close.Success ? close.Index : sql.Length)], from)) Add(m);
        }
        var flat = FlattenParentheses(sql);
        foreach (Match declare in Declare.Matches(sql))
        {
            var from = declare.Index + declare.Length;
            var close = DeclareEnd.Match(flat, from);
            var to = close.Success ? close.Index : sql.Length;
            while (from < to)
            {
                var comma = flat.IndexOf(',', from, to - from);
                var stop = comma < 0 ? to : comma;
                if (Declarator.Match(sql[..stop], from) is { Success: true } m && string.IsNullOrWhiteSpace(sql[from..m.Index])) Add(m);
                from = stop + 1;
            }
        }
        return found;
    }

    /// <summary>In <paramref name="offset"/> si sta scrivendo il nome di un nuovo parametro o di una nuova variabile.</summary>
    public static bool IsDeclaring(string text, int offset)
    {
        var before = MaskedBefore(text, offset);
        return IsDeclaring(before);
    }

    private static bool IsDeclaring(string before)
    {
        if (Header.Matches(before).LastOrDefault() is { } header)
        {
            var tail = before[(header.Index + header.Length)..];
            if (!HeaderEnd.IsMatch(tail)) return !tail.TrimEnd().EndsWith('=');
        }
        if (Declare.Matches(before).LastOrDefault() is not { } declare) return false;
        var flat = FlattenParentheses(before[(declare.Index + declare.Length)..]);
        return !DeclareEnd.IsMatch(flat) && string.IsNullOrWhiteSpace(flat[(flat.LastIndexOf(',') + 1)..]);
    }

    /// <summary>In <paramref name="offset"/> ci si aspetta un tipo di dato: «@nome |», «RETURNS |», «CAST(x AS |», «CONVERT(|», colonne di CREATE TABLE.</summary>
    public static bool IsTypePosition(string text, int offset)
    {
        var before = MaskedBefore(text, offset);
        if (AfterReturns.IsMatch(before)) return true;
        if (AfterVariable.Match(before) is { Success: true } variable && IsDeclaring(before[..variable.Index])) return true;
        var open = EnclosingParenthesis(before);
        if (open < 0) return false;
        var outside = before[..open];
        var inside = before[(open + 1)..];
        if (Regex.IsMatch(outside, @"\b(?:TRY_)?CAST\s*$", RegexOptions.IgnoreCase)) return Regex.IsMatch(inside, @"\bAS\s+$", RegexOptions.IgnoreCase);
        if (Regex.IsMatch(outside, @"\b(?:TRY_)?CONVERT\s*$", RegexOptions.IgnoreCase)) return string.IsNullOrWhiteSpace(inside);
        if (!Regex.IsMatch(outside, @"\bTABLE\s*(?:IF\s+NOT\s+EXISTS\s+)?(?:[\w#@.]+\s*)?$", RegexOptions.IgnoreCase)) return false;
        var column = FlattenParentheses(inside);
        return Regex.IsMatch(column[(column.LastIndexOf(',') + 1)..], @"^\s*(?!(?:CONSTRAINT|PRIMARY|FOREIGN|UNIQUE|CHECK|KEY|INDEX)\b)\w+\s+$", RegexOptions.IgnoreCase);
    }

    /// <summary>Si è subito dopo EXEC (ed eventualmente lo schema): serve il nome di una procedura.</summary>
    public static bool IsRoutinePosition(string text, int offset)
    {
        var start = BatchAt(text, offset).Start;
        return CallStart.Match(text[start..offset]) is { Success: true } m && IsCode(text, start, offset, m.Index);
    }

    /// <summary>Procedura di cui si stanno scrivendo gli argomenti e, se si è all'inizio di un argomento, true.</summary>
    public static (string Name, bool ArgumentStart)? CalledRoutine(string text, int offset)
    {
        var start = BatchAt(text, offset).Start;
        var m = Call.Match(text[start..offset]);
        if (!m.Success || !IsCode(text, start, offset, m.Index)) return null;
        var args = FlattenParentheses(Mask(m.Groups["args"].Value));
        if (DeclareEnd.IsMatch(args)) return null;
        return (m.Groups["name"].Value.Trim('[', ']'), string.IsNullOrWhiteSpace(args[(args.LastIndexOf(',') + 1)..]));
    }

    private static bool IsCode(string text, int start, int offset, int index) => !char.IsWhiteSpace(Mask(text[start..offset])[index]);

    private static string MaskedBefore(string text, int offset)
    {
        var start = BatchAt(text, offset).Start;
        return Mask(text[start..offset]);
    }

    private static int EnclosingParenthesis(string masked)
    {
        var depth = 0;
        for (var i = masked.Length - 1; i >= 0; i--)
        {
            if (masked[i] == ')') depth++;
            else if (masked[i] == '(' && depth-- == 0) return i;
        }
        return -1;
    }

    /// <summary>Svuota il contenuto delle parentesi chiuse o aperte, mantenendo la lunghezza.</summary>
    private static string FlattenParentheses(string masked)
    {
        var chars = masked.ToCharArray();
        var depth = 0;
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] == '(') { depth++; chars[i] = '_'; }
            else if (chars[i] == ')') { depth = Math.Max(0, depth - 1); chars[i] = '_'; }
            else if (depth > 0) chars[i] = '_';
        }
        return new string(chars);
    }
}
