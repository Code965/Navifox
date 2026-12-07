using Navifox.App.Services;
using Navifox.Core.DataGen;
using Navifox.Core.Models;
using Xunit;

namespace Navifox.AppTests;

/// <summary>Le risposte dell'assistente sono testo libero: i parser devono accettare solo proposte sicure e riferite a oggetti esistenti.</summary>
public sealed class AiAssistTests
{
    [Fact]
    public void IlJsonSiEstraeAncheDaUnBloccoConTestoIntorno()
    {
        var json = AiAssist.ExtractJson("Ecco la proposta:\n```json\n{\"where\": \"citta = 'Roma'\",}\n```\nFammi sapere.");
        Assert.NotNull(json);
        Assert.Equal("citta = 'Roma'", json!["where"]!.GetValue<string>());
        Assert.Null(AiAssist.ExtractJson("nessun json qui"));
        Assert.Null(AiAssist.ExtractJson(null));
    }

    [Theory]
    [InlineData("{\"where\":\"citta = 'Milano' AND anno >= 2024\"}", "citta = 'Milano' AND anno >= 2024")]
    [InlineData("{\"where\":\"WHERE email IS NULL\"}", "email IS NULL")]
    [InlineData("{\"where\":\"note = 'delete; drop -- ok'\"}", "note = 'delete; drop -- ok'")]
    public void IlFiltroAccettaSoloUnaCondizione(string answer, string expected) =>
        Assert.Equal(expected, AiAssist.ParseWhere(answer));

    [Theory]
    [InlineData("{\"where\":\"1=1; DROP TABLE clienti\"}")]
    [InlineData("{\"where\":\"id IN (SELECT id FROM t) OR 1=1 -- \"}")]
    [InlineData("{\"where\":\"id = 1 /* commento */\"}")]
    [InlineData("{\"where\":\"id IN (DELETE FROM t RETURNING id)\"}")]
    [InlineData("{\"where\":\"pg_sleep(10) IS NULL\"}")]
    [InlineData("{\"where\":\"\"}")]
    [InlineData("niente")]
    public void IlFiltroRifiutaIstruzioniECommenti(string answer) =>
        Assert.Null(AiAssist.ParseWhere(answer));

    [Fact]
    public void IGeneratoriValgonoSoloPerColonneEsistentiETipiValidi()
    {
        var kinds = AiAssist.ParseKinds("{\"EMAIL\":\"Email\",\"nome\":\"firstname\",\"fantasma\":\"City\",\"telefono\":\"Inventato\"}", ["email", "nome", "telefono"]);
        Assert.Equal(2, kinds.Count);
        Assert.Equal(FakeKind.Email, kinds["email"]);
        Assert.Equal(FakeKind.FirstName, kinds["nome"]);
    }

    [Fact]
    public void IlMascheramentoEscludeChiaviTabelleSconosciuteETipiNonSostitutivi()
    {
        IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>> tables = new Dictionary<string, IReadOnlyList<ColumnInfo>>
        {
            ["clienti"] = [new("id", "int", false, IsPrimaryKey: true), new("rag_soc", "varchar(100)", true), new("nota_libera", "text", true), new("totale", "decimal", true)],
        };
        var answer = """
            {"clienti":{"id":"Integer","rag_soc":"Company","nota_libera":"Text","totale":"Skip","inesistente":"Email"},
             "altra":{"x":"Email"}}
            """;
        var result = AiAssist.ParseSensitive(answer, tables);
        Assert.Single(result);
        var columns = result["clienti"];
        Assert.Equal(FakeKind.Company, columns["rag_soc"]);
        Assert.Equal(FakeKind.Text, columns["nota_libera"]);
        Assert.False(columns.ContainsKey("id"));
        Assert.False(columns.ContainsKey("totale"));
        Assert.False(columns.ContainsKey("inesistente"));
    }

    [Fact]
    public void LAbbinamentoUsaOgniCampoDelFileUnaSolaVolta()
    {
        var mapping = AiAssist.ParseMapping(
            "{\"company_name\":\"Ragione sociale\",\"email\":\" e-mail \",\"note\":\"Ragione sociale\",\"fantasma\":\"Città\",\"city\":\"Inesistente\"}",
            ["company_name", "email", "note", "city"], ["Ragione sociale", "E-mail", "Città"]);
        Assert.Equal(2, mapping.Count);
        Assert.Equal("Ragione sociale", mapping["company_name"]);
        Assert.Equal("E-mail", mapping["email"]);
    }

    [Fact]
    public void LaStrutturaPropostaSeparaLunghezzaEDecimaliEScartaDoppioni()
    {
        var proposal = AiAssist.ParseTableDesign("""
            ```json
            {"name":"prenotazioni","comment":"Prenotazioni delle camere",
             "columns":[
               {"name":"id","type":"int","primaryKey":true,"autoIncrement":true,"notNull":true},
               {"name":"cliente_id","type":"int","notNull":true},
               {"name":"importo","type":"decimal(10,2)"},
               {"name":"stato","type":"varchar(20)","default":"'nuova'","comment":"Stato"},
               {"name":"ID","type":"bigint"},
               {"name":"","type":"int"}],
             "foreignKeys":[
               {"columns":["cliente_id"],"referencedTable":"clienti","referencedColumns":["id"]},
               {"columns":["manca"],"referencedTable":"x","referencedColumns":["id"]}]}
            ```
            """);
        Assert.NotNull(proposal);
        Assert.Equal("prenotazioni", proposal!.Name);
        Assert.Equal(4, proposal.Columns.Count);
        var importo = proposal.Columns.Single(c => c.Name == "importo");
        Assert.Equal(("decimal", 10, 2), (importo.Type.ToLowerInvariant(), importo.Length, importo.Decimals));
        var stato = proposal.Columns.Single(c => c.Name == "stato");
        Assert.Equal(20, stato.Length);
        Assert.Equal("Stato", stato.Comment);
        Assert.True(proposal.Columns[0].PrimaryKey);
        var key = Assert.Single(proposal.ForeignKeys);
        Assert.Equal("clienti", key.ReferencedTable);
        Assert.Null(AiAssist.ParseTableDesign("{\"columns\":[]}"));
    }

    [Fact]
    public void ICommentiValgonoSoloPerCampiEsistenti()
    {
        var comments = AiAssist.ParseComments("{\"table\":\"Anagrafica clienti\",\"columns\":{\"NOME\":\"Nome di battesimo\",\"fantasma\":\"x\",\"email\":\"\"}}", ["nome", "email"]);
        Assert.Equal("Anagrafica clienti", comments.Table);
        Assert.Equal("Nome di battesimo", Assert.Single(comments.Columns).Value);
        Assert.Equal("nome", comments.Columns.Keys.Single());
    }

    [Fact]
    public void LeColonneIndicateDallIaSiMascheranoInsiemeAQuelleRiconosciute()
    {
        ColumnInfo[] columns = [new("id", "int", false, IsPrimaryKey: true), new("email", "varchar(100)", true), new("rag_soc", "varchar(100)", true), new("cliente_id", "int", true)];
        var withoutAi = DataMasker.For(columns, excludedColumns: ["cliente_id"]);
        Assert.DoesNotContain(withoutAi!.MaskedColumns, c => c.Column == "rag_soc");

        var overrides = new Dictionary<string, FakeKind> { ["rag_soc"] = FakeKind.Company, ["cliente_id"] = FakeKind.Integer, ["id"] = FakeKind.Integer };
        var masker = DataMasker.For(columns, excludedColumns: ["cliente_id"], overrides: overrides);
        Assert.Contains(masker!.MaskedColumns, c => c is { Column: "rag_soc", Kind: FakeKind.Company });
        Assert.Contains(masker.MaskedColumns, c => c.Column == "email");
        Assert.DoesNotContain(masker.MaskedColumns, c => c.Column is "id" or "cliente_id");
        var row = masker.Mask([1, "mario@example.com", "Rossi S.p.A.", 7]);
        Assert.Equal(1, row[0]);
        Assert.Equal(7, row[3]);
        Assert.NotEqual("Rossi S.p.A.", row[2]);
    }
}
