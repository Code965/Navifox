using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;
using Navifox.Core.DataGen;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>
/// «Rileva con l'IA» per il mascheramento: l'assistente legge solo nomi e tipi delle colonne delle tabelle scelte (mai i dati)
/// e indica i campi personali che il riconoscimento per nome non trova. Le colonne proposte si aggiungono a quelle riconosciute
/// e compaiono nella conferma prima della copia; chiavi primarie e relazioni restano comunque invariate.
/// </summary>
public partial class DataTransferViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DetectSensitiveWithAiCommand))]
    private bool _aiBusy;

    [ObservableProperty] private string _aiMaskingInfo = string.Empty;

    private Dictionary<string, Dictionary<string, FakeKind>> _aiMasking = new(StringComparer.Ordinal);
    private string? _aiMaskingScope;
    private CancellationTokenSource? _aiRun;

    private bool CanDetectSensitiveWithAi() => !AiBusy;

    [RelayCommand]
    private void StopAi() => _aiRun?.Cancel();

    /// <summary>Colonne aggiunte dall'assistente per una tabella; vuoto se la rilevazione riguarda un altro schema.</summary>
    private IReadOnlyDictionary<string, FakeKind>? AiMaskingFor(string table) =>
        _aiMaskingScope == TableScope() && _aiMasking.TryGetValue(table, out var columns) ? columns : null;

    [RelayCommand(CanExecute = nameof(CanDetectSensitiveWithAi))]
    private async Task DetectSensitiveWithAiAsync()
    {
        if (SourceProfile is not { } profile || SourceDatabase is not { } database || SourceSchema is not { } schema) { AiMaskingInfo = "Scegli prima l'origine."; return; }
        var chosen = Tables.Where(table => !table.IsView && (AllTablesAtRun || table.IsSelected)).Select(table => table.Name).ToList();
        if (chosen.Count == 0) { AiMaskingInfo = "Seleziona almeno una tabella."; return; }
        _aiRun?.Cancel();
        var run = _aiRun = new CancellationTokenSource();
        var scope = TableScope();
        AiBusy = true;
        AiMaskingInfo = $"L'assistente sta cercando i campi personali… ({SqlAssistant.Description})";
        try
        {
            var tables = new Dictionary<string, IReadOnlyList<ColumnInfo>>(StringComparer.Ordinal);
            foreach (var name in chosen.Take(80))
                tables[name] = await _databaseAccess.GetColumnsAsync(profile, database, schema, name, run.Token);
            var (answer, error) = await AiAssist.RequestAsync(AiAssist.SensitivePrompt(tables), profile.Kind, run.Token);
            if (answer is null) { AiMaskingInfo = error ?? string.Empty; return; }
            _aiMasking = AiAssist.ParseSensitive(answer, tables);
            _aiMaskingScope = scope;
            AnonymizeData = true;
            var found = _aiMasking.Where(pair => pair.Value.Count > 0).ToList();
            AiMaskingInfo = found.Count == 0
                ? "L'assistente non ha trovato altri campi personali oltre a quelli riconosciuti per nome."
                : "Campi indicati dall'assistente (si aggiungono a quelli riconosciuti; li ritrovi nella conferma prima della copia):\n"
                  + string.Join("\n", found.Select(pair => $"{pair.Key}: {string.Join(", ", pair.Value.Select(column => $"{column.Key} ({FakeKinds.Label(column.Value)})"))}"));
        }
        catch (OperationCanceledException) { AiMaskingInfo = "Richiesta all'assistente interrotta."; }
        catch (Exception exception) { AiMaskingInfo = exception.Message; }
        finally { if (_aiRun == run) { AiBusy = false; _aiRun = null; } }
    }
}
