using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;

namespace Navifox.App.ViewModels;

/// <summary>
/// Filtro in linguaggio naturale: l'assistente traduce la richiesta in una condizione WHERE (solo i nomi e i tipi delle colonne
/// vanno al modello, mai i dati). La condizione diventa un criterio «SQL personalizzato» visibile e modificabile nel pannello filtro.
/// </summary>
public partial class TableTabViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FilterWithAiCommand))]
    private bool _aiFilterBusy;

    private CancellationTokenSource? _aiFilterRun;

    private bool CanFilterWithAi() => !AiFilterBusy;

    [RelayCommand]
    private void StopAiFilter() => _aiFilterRun?.Cancel();

    [RelayCommand(CanExecute = nameof(CanFilterWithAi))]
    private async Task FilterWithAiAsync()
    {
        var request = await _dialogs.PromptAsync("Filtra con l'IA",
            "Descrivi quali righe vuoi vedere (es. «clienti di Milano iscritti nel 2024 senza email»). L'assistente propone la condizione: la trovi nel pannello filtro.",
            string.Empty, "Filtra");
        if (string.IsNullOrWhiteSpace(request) || Columns.Count == 0) return;
        await FilterWithAiAsync(request);
    }

    /// <summary>Chiede la condizione all'assistente, la aggiunge come criterio personalizzato e applica il filtro.</summary>
    public async Task<bool> FilterWithAiAsync(string request)
    {
        _aiFilterRun?.Cancel();
        var run = _aiFilterRun = new CancellationTokenSource();
        AiFilterBusy = true;
        StatusMessage = $"L'assistente sta scrivendo il filtro… ({SqlAssistant.Description})";
        try
        {
            var (answer, error) = await AiAssist.RequestAsync(AiAssist.FilterPrompt(request, Columns.ToList(), TableName, _provider.Kind), _provider.Kind, run.Token);
            if (answer is null) { StatusMessage = error ?? string.Empty; return false; }
            var where = AiAssist.ParseWhere(answer);
            if (where is null)
            {
                StatusMessage = "L'assistente non ha proposto una condizione utilizzabile: riformula la richiesta.";
                return false;
            }
            var condition = new FilterConditionViewModel(ColumnNames)
            {
                Operator = FilterOperator.All.First(item => item.Kind == "custom"),
                Value = where,
            };
            if (Filters.Count > 0) condition.Connector = "AND";
            Filters.Add(condition);
            SelectFilter(condition);
            IsFilterOpen = true;
            await ApplyFilterAsync();
            StatusMessage = $"Filtro proposto dall'IA: {where}";
            return true;
        }
        finally { if (_aiFilterRun == run) { AiFilterBusy = false; _aiFilterRun = null; } }
    }
}
