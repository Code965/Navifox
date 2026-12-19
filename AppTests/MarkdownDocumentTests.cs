using Navifox.App.Services;
using Xunit;

namespace Navifox.AppTests;

public sealed class MarkdownDocumentTests
{
    [Fact]
    public void ParsesTypicalAssistantAnswer()
    {
        var blocks = MarkdownDocument.Parse("""
            # Piccola guida: dalla funzione a una stored procedure

            ## 1. Cosa hai scritto adesso

            Il codice **non è una stored procedure**, ma una *funzione scalare* con `RETURNS INT`:

            ```sql
            CREATE FUNCTION [dbo].[usp_findUserById] (@valore INT)
            RETURNS INT
            ```

            - prima voce
              che continua
            - seconda con **grassetto**
              1. sotto-voce numerata

            > Nota: controlla i permessi.

            ---

            | Colonna | Tipo |
            |---|---|
            | id | INT |
            """);

        Assert.Collection(blocks,
            b => Assert.Equal(1, Assert.IsType<MarkdownHeading>(b).Level),
            b => Assert.Equal("1. Cosa hai scritto adesso", MarkdownDocument.Plain(Assert.IsType<MarkdownHeading>(b).Inlines)),
            b =>
            {
                var inlines = Assert.IsType<MarkdownParagraph>(b).Inlines;
                Assert.Contains(inlines, i => i.Text == "non è una stored procedure" && i.Style == MarkdownStyle.Bold);
                Assert.Contains(inlines, i => i.Text == "funzione scalare" && i.Style == MarkdownStyle.Italic);
                Assert.Contains(inlines, i => i.Text == "RETURNS INT" && i.Style == MarkdownStyle.Code);
            },
            b =>
            {
                var code = Assert.IsType<MarkdownCode>(b);
                Assert.Equal("sql", code.Language);
                Assert.StartsWith("CREATE FUNCTION [dbo]", code.Code);
                Assert.EndsWith("RETURNS INT", code.Code);
            },
            b => Assert.Equal("prima voce\nche continua", MarkdownDocument.Plain(Assert.IsType<MarkdownListItem>(b).Inlines)),
            b => Assert.Contains(Assert.IsType<MarkdownListItem>(b).Inlines, i => i.Style == MarkdownStyle.Bold),
            b => { var item = Assert.IsType<MarkdownListItem>(b); Assert.Equal(1, item.Depth); Assert.Equal("1.", item.Marker); },
            b => Assert.Single(Assert.IsType<MarkdownQuote>(b).Blocks),
            b => Assert.IsType<MarkdownRule>(b),
            b => { var table = Assert.IsType<MarkdownTable>(b); Assert.Equal(2, table.Header.Count); Assert.Single(table.Rows); });
    }

    [Fact]
    public void KeepsSnakeCaseAndUnclosedMarkersAsText()
    {
        var inlines = MarkdownDocument.ParseInlines("usa nome_colonna_id e 2 * 3 = 6, poi **apri");
        Assert.Equal("usa nome_colonna_id e 2 * 3 = 6, poi **apri", MarkdownDocument.Plain(inlines));
        Assert.All(inlines, i => Assert.Equal(MarkdownStyle.None, i.Style));
    }

    [Fact]
    public void HandlesLinksNestedStylesAndStreamingCode()
    {
        var link = MarkdownDocument.ParseInlines("vedi [la console](https://console.firebase.google.com) e ***tutto***");
        Assert.Contains(link, i => i.Style == MarkdownStyle.Link && i.Url == "https://console.firebase.google.com" && i.Text == "la console");
        Assert.Contains(link, i => i.Style == (MarkdownStyle.Bold | MarkdownStyle.Italic));

        // Risposta ancora in arrivo: il blocco di codice non è chiuso.
        var partial = MarkdownDocument.Parse("Ecco:\n```sql\nSELECT *\nFROM clienti");
        Assert.Equal("SELECT *\nFROM clienti", Assert.IsType<MarkdownCode>(partial[1]).Code);
        Assert.Contains("SELECT *", MarkdownDocument.ToPlainText(partial));
    }
}
