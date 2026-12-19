using System.Text;
using System.Text.RegularExpressions;

namespace Navifox.App.Services;

/// <summary>Blocchi di un testo Markdown (quello che scrivono gli assistenti AI): titoli, paragrafi, elenchi, codice, citazioni, tabelle.</summary>
public abstract record MarkdownBlock;
public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
/// <summary>Voce di elenco: <paramref name="Marker"/> è «•» oppure «1.»; <paramref name="Depth"/> parte da 0.</summary>
public sealed record MarkdownListItem(int Depth, string Marker, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record MarkdownCode(string Language, string Code) : MarkdownBlock;
public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks) : MarkdownBlock;
public sealed record MarkdownRule : MarkdownBlock;
public sealed record MarkdownTable(IReadOnlyList<IReadOnlyList<MarkdownInline>> Header, IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows) : MarkdownBlock;

[Flags]
public enum MarkdownStyle { None = 0, Bold = 1, Italic = 2, Code = 4, Strike = 8, Link = 16 }

/// <summary>Pezzo di testo con il suo stile; <see cref="LineBreak"/> = a capo dentro il paragrafo.</summary>
public sealed record MarkdownInline(string Text, MarkdownStyle Style = MarkdownStyle.None, string? Url = null)
{
    public bool LineBreak => Text == "\n";
}

public static partial class MarkdownDocument
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return ParseLines(lines);
    }

    private static List<MarkdownBlock> ParseLines(IReadOnlyList<string> lines)
    {
        var blocks = new List<MarkdownBlock>();
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new MarkdownParagraph(ParseInlines(string.Join("\n", paragraph))));
            paragraph.Clear();
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0) { Flush(); continue; }

            // Codice: ``` o ~~~ fino alla chiusura (durante lo streaming può mancare: si prende tutto il resto).
            if (FenceRegex().Match(line) is { Success: true } fence)
            {
                Flush();
                var marker = fence.Groups[2].Value;
                var indent = fence.Groups[1].Value.Length;
                var code = new List<string>();
                for (i++; i < lines.Count && !lines[i].TrimStart().StartsWith(marker, StringComparison.Ordinal); i++)
                    code.Add(lines[i].Length >= indent && string.IsNullOrWhiteSpace(lines[i][..indent]) ? lines[i][indent..] : lines[i].TrimStart());
                blocks.Add(new MarkdownCode(fence.Groups[3].Value.Trim(), string.Join("\n", code)));
                continue;
            }
            if (HeadingRegex().Match(line) is { Success: true } heading)
            {
                Flush();
                blocks.Add(new MarkdownHeading(heading.Groups[1].Value.Length, ParseInlines(heading.Groups[2].Value.TrimEnd('#', ' '))));
                continue;
            }
            if (RuleRegex().IsMatch(trimmed))
            {
                Flush();
                blocks.Add(new MarkdownRule());
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                Flush();
                var quoted = new List<string>();
                for (; i < lines.Count && lines[i].TrimStart().StartsWith('>'); i++)
                {
                    var text = lines[i].TrimStart()[1..];
                    quoted.Add(text.StartsWith(' ') ? text[1..] : text);
                }
                i--;
                blocks.Add(new MarkdownQuote(ParseLines(quoted)));
                continue;
            }
            if (ListRegex().Match(line) is { Success: true } item)
            {
                Flush();
                var depth = Indent(item.Groups[1].Value) / 2;
                var bullet = item.Groups[2].Value;
                var marker = char.IsDigit(bullet[0]) ? bullet.TrimEnd(')', '.') + "." : "•";
                var text = new StringBuilder(item.Groups[3].Value);
                // Righe successive rientrate (senza un nuovo marcatore) continuano la stessa voce.
                while (i + 1 < lines.Count && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0])
                       && !ListRegex().IsMatch(lines[i + 1]) && !FenceRegex().IsMatch(lines[i + 1]))
                    text.Append('\n').Append(lines[++i].Trim());
                blocks.Add(new MarkdownListItem(Math.Min(depth, 4), marker, ParseInlines(text.ToString())));
                continue;
            }
            if (trimmed.StartsWith('|') && i + 1 < lines.Count && TableSeparatorRegex().IsMatch(lines[i + 1].Trim()))
            {
                Flush();
                var header = Cells(trimmed);
                var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
                for (i += 2; i < lines.Count && lines[i].Trim().StartsWith('|'); i++)
                    rows.Add(Cells(lines[i].Trim()).Select(ParseInlines).ToArray());
                i--;
                blocks.Add(new MarkdownTable(header.Select(ParseInlines).ToArray(), rows));
                continue;
            }
            paragraph.Add(trimmed);
        }
        Flush();
        return blocks;
    }

    private static int Indent(string whitespace) => whitespace.Sum(c => c == '\t' ? 4 : 1);

    private static string[] Cells(string row)
    {
        var inner = row.Trim();
        if (inner.StartsWith('|')) inner = inner[1..];
        if (inner.EndsWith('|')) inner = inner[..^1];
        return inner.Split('|').Select(c => c.Trim()).ToArray();
    }

    /// <summary>Stili in linea: **grassetto**, *corsivo*, `codice`, ~~barrato~~, [link](url); un a capo resta un a capo.</summary>
    public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        var result = new List<MarkdownInline>();
        Parse(text, MarkdownStyle.None, result);
        // Pezzi vicini con lo stesso stile uniti in uno.
        var merged = new List<MarkdownInline>();
        foreach (var inline in result)
        {
            if (merged.Count > 0 && !inline.LineBreak && !merged[^1].LineBreak && merged[^1].Style == inline.Style && merged[^1].Url == inline.Url)
                merged[^1] = merged[^1] with { Text = merged[^1].Text + inline.Text };
            else if (inline.Text.Length > 0) merged.Add(inline);
        }
        return merged;
    }

    private static void Parse(string text, MarkdownStyle style, List<MarkdownInline> output)
    {
        var plain = new StringBuilder();
        void Emit() { if (plain.Length > 0) { output.Add(new MarkdownInline(plain.ToString(), style)); plain.Clear(); } }
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && "\\`*_~[]()#>|-".Contains(text[i + 1])) { plain.Append(text[i + 1]); i += 2; continue; }
            if (c == '\n') { Emit(); output.Add(new MarkdownInline("\n", style)); i++; continue; }
            if (c == '`')
            {
                var ticks = 1;
                while (i + ticks < text.Length && text[i + ticks] == '`') ticks++;
                var fence = new string('`', ticks);
                var end = text.IndexOf(fence, i + ticks, StringComparison.Ordinal);
                if (end > i)
                {
                    Emit();
                    output.Add(new MarkdownInline(text[(i + ticks)..end].Trim(), style | MarkdownStyle.Code));
                    i = end + ticks;
                    continue;
                }
            }
            if (c == '[' && LinkRegex().Match(text, i) is { Success: true } link && link.Index == i)
            {
                Emit();
                var start = output.Count;
                Parse(link.Groups[1].Value, style | MarkdownStyle.Link, output);
                for (var k = start; k < output.Count; k++) output[k] = output[k] with { Url = link.Groups[2].Value };
                i += link.Length;
                continue;
            }
            if (c is '*' or '_' or '~')
            {
                var run = 1;
                while (i + run < text.Length && text[i + run] == c) run++;
                var (delimiter, added) = c switch
                {
                    '~' when run >= 2 => ("~~", MarkdownStyle.Strike),
                    '*' or '_' when run >= 3 => (new string(c, 3), MarkdownStyle.Bold | MarkdownStyle.Italic),
                    '*' or '_' when run == 2 => (new string(c, 2), MarkdownStyle.Bold),
                    '*' or '_' => (c.ToString(), MarkdownStyle.Italic),
                    _ => (string.Empty, MarkdownStyle.None),
                };
                // «_» dentro le parole (nomi_di_colonna) non è corsivo; il testo deve iniziare subito dopo il delimitatore.
                var opens = delimiter.Length > 0 && i + delimiter.Length < text.Length && !char.IsWhiteSpace(text[i + delimiter.Length])
                            && !(c == '_' && i > 0 && char.IsLetterOrDigit(text[i - 1]));
                var close = opens ? Closing(text, i + delimiter.Length, delimiter) : -1;
                if (close > 0)
                {
                    Emit();
                    Parse(text[(i + delimiter.Length)..close], style | added, output);
                    i = close + delimiter.Length;
                    continue;
                }
                plain.Append(text, i, run);
                i += run;
                continue;
            }
            plain.Append(c);
            i++;
        }
        Emit();
    }

    private static int Closing(string text, int from, string delimiter)
    {
        for (var index = text.IndexOf(delimiter, from, StringComparison.Ordinal); index > from; index = text.IndexOf(delimiter, index + 1, StringComparison.Ordinal))
        {
            var before = text[index - 1];
            var after = index + delimiter.Length < text.Length ? text[index + delimiter.Length] : ' ';
            if (char.IsWhiteSpace(before)) continue;
            if (after == delimiter[0]) continue;
            if (delimiter[0] == '_' && char.IsLetterOrDigit(after)) continue;
            if (text.IndexOf('\n', from, index - from) >= 0 && delimiter.Length == 1) return -1;
            return index;
        }
        return -1;
    }

    /// <summary>Testo senza simboli Markdown (per copiare la risposta in chiaro).</summary>
    public static string ToPlainText(IReadOnlyList<MarkdownBlock> blocks)
    {
        var text = new StringBuilder();
        MarkdownBlock? previous = null;
        foreach (var block in blocks)
        {
            if (previous is MarkdownListItem && block is not MarkdownListItem) text.AppendLine();
            previous = block;
            switch (block)
            {
                case MarkdownHeading h: text.AppendLine(Plain(h.Inlines)); break;
                case MarkdownParagraph p: text.AppendLine(Plain(p.Inlines)); break;
                case MarkdownListItem item: text.Append(new string(' ', item.Depth * 2)).Append(item.Marker).Append(' ').AppendLine(Plain(item.Inlines)); continue;
                case MarkdownCode code: text.AppendLine(code.Code); break;
                case MarkdownQuote quote: text.Append(ToPlainText(quote.Blocks)); break;
                case MarkdownRule: break;
                case MarkdownTable table:
                    text.AppendLine(string.Join("\t", table.Header.Select(Plain)));
                    foreach (var row in table.Rows) text.AppendLine(string.Join("\t", row.Select(Plain)));
                    break;
            }
            text.AppendLine();
        }
        return text.ToString().Trim();
    }

    public static string Plain(IReadOnlyList<MarkdownInline> inlines) => string.Concat(inlines.Select(i => i.Text));

    [GeneratedRegex(@"^(\s{0,3})(`{3,}|~{3,})(.*)$")] private static partial Regex FenceRegex();
    [GeneratedRegex(@"^\s{0,3}(#{1,6})\s+(.*)$")] private static partial Regex HeadingRegex();
    [GeneratedRegex(@"^(\*\s*){3,}$|^(-\s*){3,}$|^(_\s*){3,}$")] private static partial Regex RuleRegex();
    [GeneratedRegex(@"^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$")] private static partial Regex ListRegex();
    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$")] private static partial Regex TableSeparatorRegex();
    [GeneratedRegex(@"\[([^\]\n]+)\]\(([^)\s]+)\)")] private static partial Regex LinkRegex();
}
