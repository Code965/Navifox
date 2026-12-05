using Navifox.App.Services;
using Navifox.Core;

namespace Navifox.App.ViewModels;

public partial class QueryTabViewModel
{
    public bool HasResults => SelectedResultSet is not null;

    /// <summary>Copia i valori caricati, nell'ordine visualizzato, conservando i tipi per l'incolla tra tabelle.</summary>
    public GridRowsClipboard? CopyResultRows(IReadOnlyCollection<TableRowViewModel>? selected = null)
    {
        if (Columns.Count == 0) return null;
        var rows = selected is { Count: > 0 } ? Rows.Where(selected.Contains).ToArray() : Rows.ToArray();
        if (rows.Length == 0) return null;
        return new GridRowsClipboard(Columns.Select(column => column.Name).ToArray(),
            rows.Select(row => Enumerable.Range(0, Columns.Count).Select(index => ClipboardCell.From(row.ValueAt(index))).ToArray()).ToArray(),
            $"{_profile.Name} · risultati query");
    }

    /// <summary>Il wizard usa uno snapshot del risultato corrente: non riesegue SELECT, batch o stored procedure.</summary>
    public ExportWizardViewModel? CreateResultExport(IReadOnlyList<TableRowViewModel> selected)
    {
        if (_dialogs is null || SelectedResultSet is not { } result) return null;
        return new ExportWizardViewModel(_databaseAccess, _dialogs, _profile, SelectedDatabase ?? string.Empty,
            string.Empty, "risultato_query", Columns.ToArray(), string.Empty, Rows.ToArray(), selected.ToArray(), result.Rows.Count,
            resultRows: result.Rows.ToArray());
    }

    public Task ExportResultsAsync(IReadOnlyList<TableRowViewModel> selected) =>
        CreateResultExport(selected) is { } wizard ? _dialogs!.ShowExportWizardAsync(wizard) : Task.CompletedTask;
}
