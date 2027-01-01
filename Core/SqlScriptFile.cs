using System.Text.RegularExpressions;
using Navifox.Core.Models;

namespace Navifox.Core;

/// <summary>File .sql di procedure, funzioni, trigger ed eventi da tenere nel progetto: nome proposto e contenuto eseguibile.</summary>
public static class SqlScriptFile
{
    private static readonly Regex Numbered = new(@"^(?<number>\d{1,6})\s*-\s*Create\s+\[", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Segue i nomi già presenti nella cartella: se l'oggetto ha un file propone quello, se i file sono numerati
    /// («12 - Create [dbo].[usp_x].sql») usa il numero successivo.
    /// </summary>
    public static string ProposeName(IEnumerable<string> existingFiles, DatabaseKind kind, string schema, string name)
    {
        var files = existingFiles.ToArray();
        var qualified = kind is DatabaseKind.SqlServer or DatabaseKind.PostgreSql;
        string E(string text) => Regex.Escape(Safe(text));
        var same = new Regex($@"^(?:\d+\s*-\s*)?(?:Create\s+)?(?:\[{E(schema)}\]\.\[{E(name)}\]|{(qualified ? $@"(?:{E(schema)}\.)?" : string.Empty)}{E(name)})\.sql$", RegexOptions.IgnoreCase);
        if (files.FirstOrDefault(file => same.IsMatch(file)) is { } existing) return existing;
        var numbers = files.Select(file => Numbered.Match(file)).Where(m => m.Success).Select(m => int.Parse(m.Groups["number"].Value)).ToArray();
        if (numbers.Length > 0) return Safe($"{numbers.Max() + 1} - Create [{schema}].[{name}]") + ".sql";
        return Safe(qualified ? $"{schema}.{name}" : name) + ".sql";
    }

    /// <summary>Script completo: GO e opzioni di sessione per SQL Server, DELIMITER per MySQL.</summary>
    public static string Content(DatabaseKind kind, string definition)
    {
        var body = definition.Trim();
        var text = kind switch
        {
            // Uno script che contiene già i suoi GO resta com'è.
            DatabaseKind.SqlServer when Regex.IsMatch(body, @"^[ \t]*GO[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline) => body + "\n",
            DatabaseKind.SqlServer => $"SET ANSI_NULLS ON\nGO\n\nSET QUOTED_IDENTIFIER ON\nGO\n\n{body}\nGO\n",
            DatabaseKind.MySql => $"DELIMITER $$\n{body.TrimEnd(';')}$$\nDELIMITER ;\n",
            _ => body.TrimEnd(';') + ";\n",
        };
        return text.ReplaceLineEndings("\r\n");
    }

    private static string Safe(string name) => Regex.Replace(name, @"[<>:""/\\|?*\x00-\x1F]", "_");
}
