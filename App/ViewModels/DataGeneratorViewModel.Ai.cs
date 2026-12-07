using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;

namespace Navifox.App.ViewModels;

/// <summary>
/// «Suggerisci con l'IA»: dai nomi e dai tipi delle colonne (mai dai dati) l'assistente sceglie il generatore più realistico
/// per ciascuna. Le scelte compilano l'elenco: l'utente le rivede, aggiorna l'anteprima e solo allora genera.
/// </summary>
public partial class DataGeneratorViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SuggestWithAiCommand))]
    private bool _aiBusy;

    private CancellationTokenSource? _aiRun;

    private bool CanSuggestWithAi() => IsReady && !AiBusy;

    partial void OnIsReadyChanged(bool value) => SuggestWithAiCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void StopAi() => _aiRun?.Cancel();

    [RelayCommand(CanExecute = nameof(CanSuggestWithAi))]
    private async Task SuggestWithAiAsync()
    {
        var candidates = Columns.Where(column => !column.IsAutomatic).ToList();
        if (candidates.Count == 0) { StatusMessage = "Nessuna colonna da compilare: sono tutte automatiche o calcolate."; return; }
        _aiRun?.Cancel();
        var run = _aiRun = new CancellationTokenSource();
        AiBusy = true;
        StatusMessage = $"L'assistente sta scegliendo i generatori… ({SqlAssistant.Description})";
        try
        {
            var prompt = AiAssist.GeneratorPrompt(_table, candidates.Select(column => (column.Name, column.Type)));
            var (answer, error) = await AiAssist.RequestAsync(prompt, _profile.Kind, run.Token);
            if (answer is null) { StatusMessage = error ?? string.Empty; return; }
            var changed = ApplySuggestions(AiAssist.ParseKinds(answer, candidates.Select(column => column.Name)));
            StatusMessage = changed == 0
                ? "L'assistente conferma le regole già scelte."
                : $"L'assistente ha cambiato {changed} generatori: controllali e aggiorna l'anteprima prima di generare.";
        }
        finally { if (_aiRun == run) { AiBusy = false; _aiRun = null; } }
    }

    /// <summary>Applica i generatori proposti alle colonne non automatiche; restituisce quante scelte sono cambiate.</summary>
    public int ApplySuggestions(IReadOnlyDictionary<string, Navifox.Core.DataGen.FakeKind> kinds)
    {
        var changed = 0;
        foreach (var column in Columns)
        {
            if (column.IsAutomatic || !kinds.TryGetValue(column.Name, out var kind)) continue;
            // Chiavi esterne ed ENUM dipendono dalla struttura reale: le riconosce già il programma, l'assistente non le introduce né le toglie.
            if (column.SelectedKind.Kind is Navifox.Core.DataGen.FakeKind.ForeignKey or Navifox.Core.DataGen.FakeKind.Enum) continue;
            if (kind is Navifox.Core.DataGen.FakeKind.ForeignKey or Navifox.Core.DataGen.FakeKind.Enum) continue;
            var option = GeneratorColumnChoice.Options.FirstOrDefault(item => item.Kind == kind);
            if (option is null || option.Kind == column.SelectedKind.Kind) continue;
            column.SelectedKind = option;
            changed++;
        }
        return changed;
    }
}
