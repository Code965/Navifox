using System.Reflection;
using Navifox.App.Services;
using Navifox.App.ViewModels;
using Navifox.Core.Models;
using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    [Fact]
    public void LaChatRicordaLaVisibilitaESiAlternaAlleInformazioniSenzaCambiareLaPreferenza()
    {
        var oldChat = AppSettings.Current.ShowChatOnStartup;
        var oldInfo = AppSettings.Current.ShowInfoOnStartup;
        try
        {
            var (window, _) = CreateTreeWindow();
            window.IsChatVisible = false;
            window.IsInfoVisible = false;
            window.ToggleChatCommand.Execute(null);
            Assert.True(window.IsRightPanelVisible);
            Assert.False(window.IsInfoPanelActive);
            Assert.False(window.IsInfoVisible);
            AppSettings.Load();
            var (reopened, _) = CreateTreeWindow();
            Assert.True(reopened.IsChatVisible);
            Assert.False(reopened.IsInfoVisible);
            reopened.ToggleInfoCommand.Execute(null);
            Assert.False(reopened.IsChatVisible);
            Assert.True(reopened.IsInfoPanelActive);
            reopened.ToggleChatCommand.Execute(null);
            reopened.Chat.CloseCommand.Execute(null);
            Assert.True(reopened.IsInfoPanelActive);
            Assert.True(reopened.IsInfoVisible);
        }
        finally
        {
            AppSettings.Current.ShowChatOnStartup = oldChat;
            AppSettings.Current.ShowInfoOnStartup = oldInfo;
            AppSettings.Current.Save();
        }
    }

    [Fact]
    public void LaVisibilitaDiEntrambeLeSidebarRestaSalvataAlRiavvio()
    {
        var settings = AppSettings.Current;
        var tree = settings.ShowTreeOnStartup;
        var info = settings.ShowInfoOnStartup;
        try
        {
            var (window, _) = CreateTreeWindow();
            window.IsTreeVisible = false;
            window.IsInfoVisible = false;
            AppSettings.Load();
            var (reopened, _) = CreateTreeWindow();
            Assert.False(reopened.IsTreeVisible);
            Assert.False(reopened.IsInfoVisible);
            reopened.ToggleTreeCommand.Execute(null);
            AppSettings.Load();
            Assert.True(CreateTreeWindow().Window.IsTreeVisible);
            Assert.False(CreateTreeWindow().Window.IsInfoVisible);
        }
        finally
        {
            AppSettings.Current.ShowTreeOnStartup = tree;
            AppSettings.Current.ShowInfoOnStartup = info;
            AppSettings.Current.Save();
        }
    }

    [Fact]
    public void SelezionareUnaConnessioneMostraLaHomeESvuotaIlContestoPrecedente()
    {
        var (window, probe) = CreateTreeWindow();
        probe.ListDatabases = (_, _) => Task.FromResult<IReadOnlyList<string>>(["main"]);
        probe.ListTables = _ => Task.FromResult<IReadOnlyList<DatabaseObjectInfo>>([new("prima_tabella", "TABLE")]);
        var profile = fixture.Profile("Prima connessione");
        var category = new TreeNodeViewModel("Tabelle", "table", TreeNodeKind.Category, profile, "main", "main", "Tabelle");
        window.SelectedNode = category;
        Assert.False(window.ShowWelcome);
        Assert.Single(window.ObjectsTab.VisibleObjects);
        window.ObjectsTab.SearchText = "filtro precedente";
        window.SelectedNode = new TreeNodeViewModel("Altra connessione", "server", TreeNodeKind.Connection, fixture.Profile("Seconda connessione"));
        Assert.True(window.ShowWelcome);
        Assert.Same(window.ObjectsTab, window.SelectedTab);
        Assert.Null(window.ObjectsTab.Source);
        Assert.Empty(window.ObjectsTab.VisibleObjects);
        Assert.Empty(window.ObjectsTab.SearchText);
        Assert.Null(window.ObjectsTab.SelectedObject);
    }

    [Fact]
    public async Task ChiudiConnessioneRichiudeIlRamoAncheSeIlCaricamentoTerminaDopo()
    {
        var (window, probe) = CreateTreeWindow();
        var pending = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.ListDatabases = (_, _) => pending.Task; // Simula un driver che ignora l'annullamento.
        var connection = new TreeNodeViewModel("Server", "server", TreeNodeKind.Connection, fixture.Profile("Disconnessione")) { IsExpanded = true };
        window.SelectedNode = connection;
        Assert.True(connection.IsLoading);
        window.DisconnectSelectedCommand.Execute(null);
        Assert.False(connection.IsExpanded);
        pending.SetResult(["database tardivo"]);
        await WaitFor(() => !window.IsBusy);
        Assert.False(connection.IsExpanded);
        Assert.False(connection.IsLoaded);
        Assert.Equal(0, window.ConnectionCount);
        Assert.True(window.ShowWelcome);
        Assert.DoesNotContain(connection.Children, node => node.Name == "database tardivo");
    }

    [Fact]
    public async Task IlFiltroDatabaseNonCambiaLaSelezioneENonMescolaDueConnessioni()
    {
        var (window, probe) = CreateTreeWindow();
        var first = fixture.Profile("Database lenti");
        var second = fixture.Profile("Database correnti");
        var pending = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.ListDatabases = (profile, _) => profile.Id == first.Id ? pending.Task : Task.FromResult<IReadOnlyList<string>>(["main", "geo_analysis", "reporting"]);
        var access = (IDatabaseAccessService)probe;
        var tab = new QueryTabViewModel(access, first, null, false, [first, second]) { SelectedProfile = second };
        await WaitFor(() => tab.Databases.Count == 3);
        tab.DatabaseSearchText = "GEO";
        Assert.Equal("geo_analysis", Assert.Single(tab.FilteredDatabases));
        Assert.Equal("main", tab.SelectedDatabase);
        pending.SetResult(["non deve comparire"]);
        await Task.Delay(50);
        Assert.DoesNotContain("non deve comparire", tab.Databases);
        tab.DatabaseSearchText = string.Empty;
        Assert.Equal(3, tab.FilteredDatabases.Count);
        Assert.Same(window.ObjectsTab, window.SelectedTab);
    }

    [Fact]
    public async Task CopiaRisultatiConservaValoriNullIntestazioniETipi()
    {
        var profile = fixture.Profile("Copia SELECT");
        var tab = new QueryTabViewModel(fixture.Access, profile, "main", false)
            { SqlText = "SELECT 7 AS id, NULL AS vuoto, 'testo con' || char(9) || 'tab' AS valore;" };
        await tab.ExecuteAllCommand.ExecuteAsync(null);
        var copied = Assert.IsType<Navifox.Core.GridRowsClipboard>(tab.CopyResultRows(tab.Rows.ToArray()));
        copied.Validate();
        Assert.Equal(new[] { "id", "vuoto", "valore" }, copied.Columns);
        Assert.Equal("integer", copied.Rows[0][0].Type);
        Assert.Equal("null", copied.Rows[0][1].Type);
        Assert.Contains("\"testo con\ttab\"", copied.ToTsv());
    }

    [Theory]
    [InlineData("all", 3)]
    [InlineData("page", 1)]
    [InlineData("selected", 1)]
    public async Task EsportaLoSnapshotDellaSelectSenzaRieseguireLaQuery(string scope, int expectedRows)
    {
        var profile = fixture.Profile("Export SELECT " + scope);
        var tab = new QueryTabViewModel(fixture.Access, profile, "main", false, dialogs: new TestDialogs())
            { SqlText = "SELECT 1 AS id, 'prima' AS valore UNION ALL SELECT 2, 'seconda' UNION ALL SELECT 3, 'terza';" };
        await tab.ExecuteAllCommand.ExecuteAsync(null);
        tab.SetQuickFilter(0, "=2");
        var wizard = Assert.IsType<ExportWizardViewModel>(tab.CreateResultExport(tab.Rows.ToArray()));
        wizard.Scope = scope;
        wizard.Path = Path.Combine(fixture.Root, Guid.NewGuid() + ".csv");
        Assert.False(wizard.CanIncludeCreateTable);
        tab.SqlText = "SELECT 999 AS altra_colonna;";
        await tab.ExecuteAllCommand.ExecuteAsync(null);
        await wizard.StartCommand.ExecuteAsync(null);
        Assert.True(wizard.IsFinished, wizard.ErrorMessage);
        var lines = await File.ReadAllLinesAsync(wizard.Path);
        Assert.Equal(expectedRows + 1, lines.Length);
        Assert.Contains("seconda", string.Join('\n', lines));
        Assert.DoesNotContain("999", string.Join('\n', lines));
    }
}
