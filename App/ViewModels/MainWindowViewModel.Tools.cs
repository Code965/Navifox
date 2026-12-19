using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>Strumenti: Modello, Server Monitor, Trova, Cronologia, Trasferimento dati, Opzioni, Automazione.</summary>
public partial class MainWindowViewModel
{
    /// <summary>Connessione, database e schema del contesto corrente (scheda tabella aperta o nodo selezionato).</summary>
    private (ConnectionProfile Profile, string Database, string Schema)? CurrentDatabaseContext(TreeNodeViewModel? node = null)
    {
        if (node is null && SelectedTab is TableTabViewModel table && Profiles.FirstOrDefault(p => p.Id == table.ProfileId) is { } tableProfile)
            return (tableProfile, table.Database, table.Schema);
        node ??= SelectedNode;
        if (node?.Profile is not { } profile || node.Database is not { } database) return null;
        var schema = node.Schema ?? profile.Kind.DefaultSchema(database);
        return (profile, database, schema);
    }

    private void OpenOrSelect<T>(Func<T, bool> match, Func<T> create) where T : WorkspaceTabViewModel
    {
        var existing = OpenTabs.OfType<T>().FirstOrDefault(match);
        if (existing is null)
        {
            existing = create();
            OpenTabs.Add(existing);
        }
        SelectedTab = existing;
    }

    [RelayCommand]
    private async Task OpenModelAsync(TreeNodeViewModel? node)
    {
        if (CurrentDatabaseContext(node) is not { } context)
        {
            StatusMessage = "Seleziona un database nell’albero per aprire il modello relazionale.";
            return;
        }
        if (NotForDocumentStore(context.Profile, "Modello", "I database Firebase non hanno tabelle collegate da relazioni: il modello relazionale non è disponibile. I campi di ogni collezione si vedono aprendola o con «Informazioni oggetto».")) return;
        var created = false;
        OpenOrSelect<ModelTabViewModel>(
            tab => tab.Database == context.Database && tab.Schema == context.Schema && tab.TabTitle.EndsWith($"({context.Profile.Name})", StringComparison.Ordinal),
            () =>
            {
                created = true;
                return new ModelTabViewModel(_databaseAccess, context.Profile, context.Database, context.Schema,
                    table => OpenTableAsync(context.Profile, context.Database, context.Schema, table))
                {
                    Dialogs = _dialogs,
                    DesignTable = table => OpenDesigner(context.Profile, context.Database, context.Schema, table),
                    OpenScript = sql => OpenQueryFor(context.Profile, context.Database)(sql, false),
                };
            });
        if (created && SelectedTab is ModelTabViewModel model) await model.LoadAsync();
    }

    [RelayCommand]
    private void OpenServerMonitor(TreeNodeViewModel? node)
    {
        var focus = (node ?? SelectedNode) is { Profile: { } profile } ? profile.Id : (Guid?)null;
        // Firestore non ha sessioni, processi o variabili di server: nel monitor si vedono solo i database relazionali.
        OpenOrSelect<ServerMonitorViewModel>(_ => true, () => new ServerMonitorViewModel(_databaseAccess, _dialogs, Profiles.Where(p => !p.Kind.IsDocumentStore()).ToArray(), focus)
        {
            SelectedInterval = AppSettings.Current.MonitorInterval,
            ShowAiAnswer = (title, subtitle, kind, prompt, profile, database) => ShowAiAnswer(title, subtitle, kind, prompt, profile, database)
        });
    }

    [RelayCommand]
    private void OpenFind(TreeNodeViewModel? node)
    {
        if (CurrentDatabaseContext(node) is not { } context)
        {
            StatusMessage = "Seleziona un database nell’albero per cercare.";
            return;
        }
        OpenOrSelect<FindTabViewModel>(tab => tab.Database == context.Database && tab.Schema == context.Schema,
            () => new FindTabViewModel(_databaseAccess, context.Profile, context.Database, context.Schema, async (result, text) =>
            {
                await OpenTableAsync(context.Profile, context.Database, context.Schema, result.Table);
                if (result.Kind == "dati" && SelectedTab is TableTabViewModel table) await table.FilterContainsAsync(result.Column, text);
            }));
    }

    [RelayCommand]
    private void OpenHistory()
    {
        OpenOrSelect<HistoryTabViewModel>(_ => true, () => new HistoryTabViewModel(entry =>
        {
            var profile = Profiles.FirstOrDefault(p => p.Id == entry.ProfileId) ??
                (entry.ProfileId == Guid.Empty ? Profiles.FirstOrDefault(p => p.Name == entry.Connection) : null);
            if (profile is null) { StatusMessage = "La connessione originale non è disponibile. Puoi copiare o esportare l’attività."; return; }
            var tab = new QueryTabViewModel(_databaseAccess, profile, entry.Database, false, Profiles.ToArray(), _dialogs) { SqlText = entry.Sql };
            OpenTabs.Add(tab);
            SelectedTab = tab;
        }, _dialogs));
    }

    [RelayCommand]
    private async Task OpenDataTransferAsync(TreeNodeViewModel? node)
    {
        if (Profiles.Count == 0) return;
        var context = CurrentDatabaseContext(node);
        await _dialogs.ShowDataTransferAsync(new DataTransferViewModel(_databaseAccess, Profiles.ToArray(), context?.Profile, context?.Database, _dialogs, sourceSchema: context?.Schema));
    }

    [RelayCommand]
    private async Task OpenDataGeneratorAsync(TreeNodeViewModel? node)
    {
        if (node is null && SelectedTab is TableTabViewModel selected)
        { await selected.GenerateDataCommand.ExecuteAsync(null); return; }
        node ??= SelectedNode;
        if (node is not { Kind: TreeNodeKind.Table, Profile: { } profile, Database: { } database, Schema: { } schema } || node.Category == "Viste")
        { StatusMessage = "Seleziona una tabella per generare dati di prova."; return; }
        await OpenTableAsync(profile, database, schema, node.Name);
        if (SelectedTab is TableTabViewModel table) await table.GenerateDataCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task OpenOptionsAsync()
    {
        if (!await _dialogs.ShowOptionsAsync(new OptionsViewModel())) return;
        ApplySettings();
        StatusMessage = "Opzioni salvate.";
    }

    /// <summary>Applica le preferenze salvate (all'avvio e dopo «Opzioni»).</summary>
    public void ApplySettings()
    {
        var settings = AppSettings.Current;
        _themeService.Apply(settings.Theme);
        IsDarkTheme = _themeService.IsDark;
        TableTabViewModel.SetDefaults(settings.LimitRecords, settings.PageSize);
        Chat.RefreshConfiguration();
    }

    [RelayCommand]
    private void OpenAutomation() =>
        OpenOrSelect<AutomationTabViewModel>(_ => true, () => new AutomationTabViewModel(_automation, _databaseAccess, _dialogs, Profiles.ToArray()));

    [RelayCommand]
    private async Task CloseCurrentTabAsync()
    {
        if (SelectedTab is { CanClose: true } tab) await CloseTabAsync(tab);
    }

    [RelayCommand]
    private async Task CloseAllTabsAsync()
    {
        foreach (var tab in OpenTabs.Where(t => t.CanClose).ToArray()) await CloseTabAsync(tab);
        SelectedTab = ObjectsTab;
    }
}
