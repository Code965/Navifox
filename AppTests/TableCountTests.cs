using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    [Fact]
    public async Task IlTotaleSiContaDopoAverMostratoLeRigheESiConservaTraLePagine()
    {
        var profile = fixture.Profile("Conteggio in background");
        await Execute(profile, "CREATE TABLE grande(id INTEGER PRIMARY KEY, v TEXT)",
            "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n WHERE x < 250) INSERT INTO grande SELECT x, 'r' || x FROM n");
        var table = new Navifox.App.ViewModels.TableTabViewModel(fixture.Access, new TestDialogs(), profile, "main", "main", "grande") { PageSizeSetting = 100 };

        await table.LoadAsync();
        Assert.False(table.HasError, table.StatusMessage);
        Assert.Equal(100, table.Rows.Count);           // le righe ci sono già, senza aspettare il conteggio

        await table.CountTask;
        Assert.Equal(250, table.TotalRows);
        Assert.False(table.IsCounting);
        Assert.Contains("250 totali", table.RecordLabel.Replace(".", string.Empty));

        await table.NextCommand.ExecuteAsync(null);
        Assert.Equal(250, table.TotalRows);           // stesso filtro: il totale resta visibile mentre si riconta
        await table.CountTask;
        Assert.Equal(250, table.TotalRows);
        Assert.Equal(100, table.Rows.Count);
    }
}
