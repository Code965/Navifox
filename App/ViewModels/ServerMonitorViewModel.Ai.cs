using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>Server Monitor con l'IA: «Perché è lenta?» per query lente e processi, «Chi blocca chi?» per i blocchi.</summary>
public partial class ServerMonitorViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExplainSlowQueryCommand))]
    private SlowQueryRow? _selectedSlowQuery;

    /// <summary>Apre la finestra con la risposta dell'IA (impostata dalla vista; nei test resta null).</summary>
    public Action<string, string, DatabaseKind, Func<CancellationToken, Task<string>>, ConnectionProfile?, string?>? ShowAiAnswer { get; set; }

    private bool HasSlowSelection() => SelectedSlowQuery is not null;

    [RelayCommand(CanExecute = nameof(HasSlowSelection))]
    private void ExplainSlowQuery()
    {
        if (SelectedSlowQuery is not { } row) return;
        var server = Servers.FirstOrDefault(s => s.Name == row.ServerName)?.Profile;
        var stats = string.Create(CultureInfo.InvariantCulture,
            $"{row.Calls} esecuzioni, media {row.AverageMs:0.0} ms, massimo {row.MaxMs:0.0} ms, totale {row.TotalMs:0} ms, {row.Rows} righe in totale");
        AskAboutQuery(server, row.Database, row.Query, stats, "Perché è lenta?");
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ExplainProcess()
    {
        if (SelectedProcess is not { } process) return;
        if (string.IsNullOrWhiteSpace(process.Info))
        {
            StatusMessage = "Il processo selezionato non sta eseguendo una query.";
            return;
        }
        AskAboutQuery(process.Server.Profile, process.Db, process.Info,
            $"in esecuzione da {process.TimeLabel}, comando {process.Command}, stato «{process.State}»", "Perché è lenta?");
    }

    private void AskAboutQuery(ConnectionProfile? profile, string? database, string query, string statistics, string title)
    {
        if (profile is null) return;
        var db = string.IsNullOrWhiteSpace(database) || database == "—" ? null : database;
        ShowAiAnswer?.Invoke(title, $"{profile.Name}{(db is null ? string.Empty : " · " + db)}", profile.Kind, async token =>
        {
            var schema = "(schema non disponibile: database non indicato)";
            if (db is not null)
            {
                try { schema = SqlAssistant.DescribeSchema(await _databaseAccess.GetSchemaModelAsync(profile, db, profile.Kind.DefaultSchema(db), token), 30_000); }
                catch (Exception exception) when (exception is not OperationCanceledException) { schema = "(schema non leggibile)"; }
            }
            return AiAssist.SlowQueryPrompt(query, statistics, schema);
        }, profile, db);
    }

    public bool HasLocks => Locks.Count > 0;

    [RelayCommand]
    private void ExplainLocks()
    {
        if (Locks.Count == 0 && string.IsNullOrWhiteSpace(DeadlockInfo))
        {
            StatusMessage = "Nessuna attesa di blocco o deadlock da spiegare in questo momento.";
            return;
        }
        var rows = Locks.ToArray();
        var text = string.Join("\n", rows.Select(l =>
            $"[{l.ServerName}] sessione {l.WaitingPid} ({l.WaitingUser}) aspetta da {l.WaitLabel} su «{l.Resource}»: {Short(l.WaitingQuery)}\n" +
            $"    bloccata da sessione {l.BlockingPid} ({l.BlockingUser}): {Short(l.BlockingQuery)}"));
        var profile = rows.FirstOrDefault()?.Server.Profile ?? CheckedServers.FirstOrDefault()?.Profile;
        if (profile is null) return;
        var deadlock = DeadlockInfo;
        ShowAiAnswer?.Invoke("Chi blocca chi?", $"{rows.Length} attese di blocco", profile.Kind,
            _ => Task.FromResult(AiAssist.LocksPrompt(text.Length == 0 ? "(nessuna attesa in corso)" : text, deadlock)), null, null);
    }

    private static string Short(string text) => text.Length > 1500 ? text[..1500] + "…" : text;
}
