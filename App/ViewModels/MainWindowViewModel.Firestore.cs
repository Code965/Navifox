using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>
/// Database documentali (Firestore): i menu mostrano solo ciò che ha senso senza uno schema fisso
/// (dati, query, importazione/esportazione, dump, IA); progettazione, utenti, monitor e manutenzione non compaiono.
/// </summary>
public partial class MainWindowViewModel
{
    private static readonly string[] DocumentStoreCategories = ["Tabelle", "Query salvate", "Backup"];

    // Operazioni sulle collezioni che passano dal traduttore SQL di Firestore.
    private static readonly HashSet<string> DocumentTableOperations = new(StringComparer.Ordinal) { "import", "export", "dump-data", "info" };

    private IReadOnlyList<ContextAction> ForDocumentStore(TreeNodeViewModel node, IReadOnlyList<ContextAction> actions)
    {
        if (node.Profile?.Kind.IsDocumentStore() != true) return actions;
        var blocked = new HashSet<ICommand>
        {
            NewDatabaseCommand, EditDatabaseCommand, DeleteDatabaseCommand, OpenServerMonitorCommand, OpenUsersCommand, PrintCommand,
            OpenModelCommand, OpenStructureSyncCommand, OpenDataSyncCommand, PasteTablesCommand, CopyTablesCommand, NewTableCommand,
            DesignTableCommand, OpenDataGeneratorCommand, ReviewTableWithAiCommand, CommentTableWithAiCommand,
        };
        // Firestore crea una collezione con un documento vuoto; il Realtime Database non salva nodi vuoti: si parte da un INSERT.
        var extra = node.Kind == TreeNodeKind.Category && node.Category == "Tabelle" && node.Profile?.Kind == DatabaseKind.Firestore
            ? new[] { new ContextAction("Nuova collezione…", NewCollectionCommand, node, "plus"), ContextAction.Separator }
            : [];
        return Clean([.. extra, .. Filter(actions, blocked)]);
    }

    private IEnumerable<ContextAction> Filter(IEnumerable<ContextAction> actions, HashSet<ICommand> blocked)
    {
        foreach (var action in actions)
        {
            if (ReferenceEquals(action, ContextAction.Separator)) { yield return action; continue; }
            if (action.Command is { } command && blocked.Contains(command)) continue;
            if (action.Parameter is TableOperation operation && !DocumentTableOperations.Contains(operation.Kind)) continue;
            if (action.Parameter is DumpRequest { IncludeData: false }) continue;
            if (action.Children is { } children)
            {
                var kept = Clean(Filter(children, blocked).ToArray());
                if (kept.Count == 0) continue;
                yield return action with { Children = kept };
                continue;
            }
            yield return action;
        }
    }

    /// <summary>Niente separatori all'inizio, alla fine o ripetuti dopo aver tolto le voci.</summary>
    private static IReadOnlyList<ContextAction> Clean(IReadOnlyList<ContextAction> actions)
    {
        var result = new List<ContextAction>();
        foreach (var action in actions)
        {
            var separator = ReferenceEquals(action, ContextAction.Separator);
            if (separator && (result.Count == 0 || ReferenceEquals(result[^1], ContextAction.Separator))) continue;
            result.Add(action);
        }
        while (result.Count > 0 && ReferenceEquals(result[^1], ContextAction.Separator)) result.RemoveAt(result.Count - 1);
        return result;
    }

    /// <summary>Avvisa e restituisce true se il comando non vale per un database documentale.</summary>
    private bool NotForDocumentStore(ConnectionProfile? profile, string title, string message)
    {
        if (profile?.Kind.IsDocumentStore() != true) return false;
        Notify(title, message);
        return true;
    }

    /// <summary>Firestore crea una collezione con il primo documento: si chiede il nome e si crea un documento vuoto.</summary>
    [RelayCommand]
    private async Task NewCollectionAsync(TreeNodeViewModel? node)
    {
        if (node?.Profile is not { } profile || node.Database is not { } database) return;
        if (await Services.SqlGuard.BlockIfReadOnlyAsync(_dialogs, profile, "Creazione di una collezione.")) return;
        var name = (await _dialogs.PromptAsync("Nuova collezione",
            "Nome della collezione. Firestore la crea con il primo documento: Navifox aggiunge un documento vuoto, che puoi compilare o cancellare dalla griglia.",
            string.Empty, "Crea"))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (name.Contains('/')) { await _dialogs.ShowMessageAsync("Nuova collezione", "Il nome non può contenere «/»: per le sottocollezioni usa l'editor SQL (INSERT INTO `collezione/id/sottocollezione` …).", isError: true); return; }
        try
        {
            var provider = _databaseAccess.Provider(profile);
            await using var connection = await _databaseAccess.OpenAsync(profile, database, CancellationToken.None);
            await provider.ExecuteAsync(connection, $"INSERT INTO {provider.QuoteIdentifier(name)} DEFAULT VALUES", 0, CancellationToken.None);
            StatusMessage = $"Collezione «{name}» creata con un documento vuoto.";
            await RefreshNodeCommand.ExecuteAsync(node);
        }
        catch (Exception error) { await _dialogs.ShowMessageAsync("Nuova collezione", error.Message, isError: true); }
    }
}
