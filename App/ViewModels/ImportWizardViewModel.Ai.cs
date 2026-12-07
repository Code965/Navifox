using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;

namespace Navifox.App.ViewModels;

/// <summary>
/// «Associa con l'IA»: l'assistente abbina i campi del file alle colonne anche quando i nomi non coincidono
/// (es. «Ragione sociale» → company_name). Riceve solo le intestazioni e le colonne, mai le righe del file;
/// la mappatura resta modificabile e l'importazione parte solo con «Avanti».
/// </summary>
public partial class ImportWizardViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MapWithAiCommand))]
    private bool _aiBusy;

    [ObservableProperty] private string _aiMappingInfo = string.Empty;

    private CancellationTokenSource? _aiRun;

    private bool CanMapWithAi() => !AiBusy;

    [RelayCommand]
    private void StopAi() => _aiRun?.Cancel();

    [RelayCommand(CanExecute = nameof(CanMapWithAi))]
    private async Task MapWithAiAsync()
    {
        if (Mappings.Count == 0 || _fields.Count == 0) { AiMappingInfo = "Niente da associare."; return; }
        _aiRun?.Cancel();
        var run = _aiRun = new CancellationTokenSource();
        AiBusy = true;
        AiMappingInfo = $"L'assistente sta abbinando i campi… ({SqlAssistant.Description})";
        try
        {
            var prompt = AiAssist.ImportMappingPrompt(_table, Mappings.Select(mapping => mapping.TargetInfo), _fields);
            var (answer, error) = await AiAssist.RequestAsync(prompt, _profile.Kind, run.Token);
            if (answer is null) { AiMappingInfo = error ?? string.Empty; return; }
            var applied = ApplyMapping(AiAssist.ParseMapping(answer, Mappings.Select(mapping => mapping.Target), _fields));
            AiMappingInfo = applied == 0
                ? "L'assistente non ha trovato abbinamenti: associa i campi a mano."
                : $"{applied} colonne associate dall'assistente: controlla la mappatura prima di proseguire.";
        }
        finally { if (_aiRun == run) { AiBusy = false; _aiRun = null; } }
    }

    /// <summary>Applica gli abbinamenti proposti; un campo usato dall'assistente viene tolto dalle altre colonne. Restituisce le colonne associate.</summary>
    public int ApplyMapping(IReadOnlyDictionary<string, string> proposal)
    {
        var used = proposal.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var mapping in Mappings)
        {
            if (proposal.TryGetValue(mapping.Target, out var source)) mapping.Source = source;
            else if (used.Contains(mapping.Source)) mapping.Source = ColumnMapping.Ignore;
        }
        return proposal.Count;
    }
}
