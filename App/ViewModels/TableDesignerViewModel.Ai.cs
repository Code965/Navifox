using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>
/// Progetta tabella con l'IA: struttura da una descrizione e commenti di tabella e campi.
/// Le proposte compilano il designer: niente viene salvato finché l'utente non preme «Salva» (con anteprima SQL).
/// </summary>
public partial class TableDesignerViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DesignWithAiCommand), nameof(SuggestCommentsCommand))]
    private bool _aiBusy;

    private bool _commentsAfterLoad;
    private CancellationTokenSource? _aiRun;

    public bool SupportsComments => Kind != DatabaseKind.Sqlite;

    private bool CanUseAi() => !AiBusy && !IsLoading;

    /// <summary>Dal menu dell'albero: i commenti si chiedono appena la struttura è caricata.</summary>
    public void SuggestCommentsWhenLoaded()
    {
        if (IsLoading || Fields.Count == 0) _commentsAfterLoad = true;
        else _ = SuggestCommentsAsync();
    }

    partial void OnIsLoadingChanged(bool value)
    {
        DesignWithAiCommand.NotifyCanExecuteChanged();
        SuggestCommentsCommand.NotifyCanExecuteChanged();
        if (value || !_commentsAfterLoad) return;
        _commentsAfterLoad = false;
        _ = SuggestCommentsAsync();
    }

    [RelayCommand]
    private void StopAi() => _aiRun?.Cancel();

    private async Task<string?> AskAsync(string prompt, string busyMessage)
    {
        if (!SqlAssistant.IsConfigured)
        {
            StatusMessage = $"Assistente non configurato: {SqlAssistant.MissingConfiguration(SqlAssistant.Current)}. Apri Strumenti › Opzioni › Assistente SQL.";
            return null;
        }
        _aiRun?.Cancel();
        var run = _aiRun = new CancellationTokenSource();
        AiBusy = true;
        StatusMessage = $"{busyMessage} ({SqlAssistant.Description})";
        try { return await Task.Run(() => SqlAssistant.AskAsync(prompt, Kind, null, _ => { }, run.Token), run.Token); }
        catch (OperationCanceledException) { StatusMessage = "Richiesta all'assistente interrotta."; return null; }
        catch (Exception exception) { StatusMessage = exception.Message; return null; }
        finally { if (_aiRun == run) { AiBusy = false; _aiRun = null; } }
    }

    private async Task<string> OtherTablesAsync()
    {
        try { return SqlAssistant.DescribeSchema(await _databaseAccess.GetSchemaModelAsync(Profile, Database, Schema, CancellationToken.None), 30_000); }
        catch (Exception) { return "(schema non leggibile)"; }
    }

    /// <summary>«Proponi con l'IA»: dalla descrizione si compilano nome, campi, chiave primaria e chiavi esterne della nuova tabella.</summary>
    [RelayCommand(CanExecute = nameof(CanUseAi))]
    private async Task DesignWithAiAsync()
    {
        if (!IsNew)
        {
            StatusMessage = "La struttura da descrizione è per le tabelle nuove: per questa tabella usa «Proponi commenti» o la Revisione della tabella.";
            return;
        }
        var description = await _dialogs.PromptAsync("Progetta tabella con l'IA",
            "Descrivi la tabella (es. «prenotazioni con cliente, camera, data di arrivo e partenza, stato e importo»):", string.Empty, "Proponi");
        if (string.IsNullOrWhiteSpace(description)) return;
        var answer = await AskAsync(AiAssist.DesignTablePrompt(description, Kind, DataTypes, await OtherTablesAsync()), "Progetto la tabella…");
        if (answer is null) return;
        if (AiAssist.ParseTableDesign(answer) is not { } proposal)
        {
            StatusMessage = "L'assistente non ha restituito una struttura leggibile: riprova o descrivi meglio la tabella.";
            return;
        }
        ApplyProposal(proposal);
    }

    /// <summary>Sostituisce campi e chiavi esterne con la proposta (tabella nuova, ancora da salvare).</summary>
    public void ApplyProposal(AiTableProposal proposal)
    {
        if (string.IsNullOrWhiteSpace(TableName)) TableName = proposal.Name;
        if (!string.IsNullOrWhiteSpace(proposal.Comment)) TableComment = proposal.Comment;
        Fields.Clear();
        var key = 0;
        foreach (var column in proposal.Columns)
            Fields.Add(Track(new DesignFieldViewModel(this, new DesignColumn(null, column.Name, column.Type, column.Length, column.Decimals,
                NotNull: column.NotNull || column.PrimaryKey, KeyOrder: column.PrimaryKey ? ++key : 0, Default: column.Default,
                Comment: SupportsComments ? column.Comment : null, AutoIncrement: column.AutoIncrement && column.PrimaryKey))));
        ForeignKeys.Clear();
        foreach (var fk in proposal.ForeignKeys.Where(k => ReferencedTables.Contains(k.ReferencedTable, StringComparer.OrdinalIgnoreCase)))
        {
            var table = ReferencedTables.First(t => string.Equals(t, fk.ReferencedTable, StringComparison.OrdinalIgnoreCase));
            ForeignKeys.Add(Track(new DesignForeignKeyViewModel(new DesignForeignKey(null, $"fk_{TableName}_{string.Join("_", fk.Columns)}",
                fk.Columns, Schema, table, fk.ReferencedColumns))));
        }
        SelectedField = Fields.FirstOrDefault();
        SelectedForeignKey = ForeignKeys.FirstOrDefault();
        SelectedSection = 0;
        MarkDirty();
        var skipped = proposal.ForeignKeys.Count - ForeignKeys.Count;
        StatusMessage = $"Proposta dell'IA: {Fields.Count} campi, {ForeignKeys.Count} chiavi esterne"
            + (skipped > 0 ? $" ({skipped} scartate perché la tabella collegata non esiste)" : string.Empty)
            + ". Controlla e modifica, poi premi Salva: l'anteprima SQL mostra cosa verrà eseguito.";
    }

    /// <summary>«Proponi commenti»: compila solo i commenti vuoti di tabella e campi; quelli già scritti non si toccano.</summary>
    [RelayCommand(CanExecute = nameof(CanUseAi))]
    private async Task SuggestCommentsAsync()
    {
        if (!SupportsComments) { StatusMessage = "SQLite non salva i commenti di tabelle e colonne."; return; }
        if (Fields.Count == 0 || string.IsNullOrWhiteSpace(TableName)) { StatusMessage = "Aggiungi prima nome e campi della tabella."; return; }
        var answer = await AskAsync(AiAssist.CommentsPrompt(TableName, AiAssist.DescribeDesign(BuildDesign()), await OtherTablesAsync()), "Scrivo i commenti…");
        if (answer is null) return;
        var applied = ApplyComments(AiAssist.ParseComments(answer, Fields.Select(f => f.Name)));
        StatusMessage = applied == 0
            ? "Nessun commento nuovo da proporre (i commenti già scritti non vengono sostituiti)."
            : $"{applied} commenti proposti dall'IA nei campi vuoti. Rivedili nella colonna Commento e nella sezione Commento, poi premi Salva.";
    }

    /// <summary>Applica i commenti proposti ai soli campi senza commento. Restituisce quanti ne ha compilati.</summary>
    public int ApplyComments(AiCommentProposal proposal)
    {
        var applied = 0;
        if (string.IsNullOrWhiteSpace(TableComment) && !string.IsNullOrWhiteSpace(proposal.Table)) { TableComment = proposal.Table; applied++; }
        foreach (var field in Fields)
            if (string.IsNullOrWhiteSpace(field.Comment) && proposal.Columns.TryGetValue(field.Name, out var comment)) { field.Comment = comment; applied++; }
        if (applied > 0) MarkDirty();
        return applied;
    }
}
