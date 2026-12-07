using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;
using Navifox.App.Views;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>Funzioni IA dal menu dell'albero: revisione della tabella, commenti automatici, spiegazione del database.</summary>
public partial class MainWindowViewModel
{
    /// <summary>Voci «IA» del menu contestuale di una tabella.</summary>
    private ContextAction TableAiActions(TreeNodeViewModel node, bool view) => new("Intelligenza artificiale", Glyph: "star", Children:
    [
        new("Revisione della tabella…", ReviewTableWithAiCommand, node, "search", !view),
        new("Proponi i commenti…", CommentTableWithAiCommand, node, "pencil", !view && node.Profile?.Kind != DatabaseKind.Sqlite && node.Profile?.ReadOnly != true),
    ]);

    /// <summary>Finestra con la risposta dell'IA; l'SQL proposto si può aprire in una nuova query (mai eseguito da solo).</summary>
    private void ShowAiAnswer(string title, string subtitle, DatabaseKind kind, Func<CancellationToken, Task<string>> buildPrompt, ConnectionProfile? profile, string? database) =>
        AiAnswerWindow.Open(title, subtitle, AiAnswerWindow.Ask(kind, buildPrompt), profile is null ? null : sql =>
        {
            var tab = new QueryTabViewModel(_databaseAccess, profile, database, false, Profiles.ToArray(), _dialogs) { SqlText = sql };
            OpenTabs.Add(tab);
            SelectedTab = tab;
        });

    private async Task<string> SchemaTextAsync(ConnectionProfile profile, string database, string schema, CancellationToken token, int maxChars = 40_000)
    {
        try { return SqlAssistant.DescribeSchema(await _databaseAccess.GetSchemaModelAsync(profile, database, schema, token), maxChars); }
        catch (Exception exception) when (exception is not OperationCanceledException) { return "(schema non leggibile)"; }
    }

    [RelayCommand]
    private void ReviewTableWithAi(TreeNodeViewModel? node)
    {
        if (node is not { Kind: TreeNodeKind.Table, Profile: { } profile, Database: { } database, Schema: { } schema }) return;
        var table = node.Name;
        ShowAiAnswer($"Revisione di «{table}»", $"{profile.Name} · {database}", profile.Kind, async token =>
        {
            var design = await _databaseAccess.GetTableDesignAsync(profile, database, schema, table, token);
            return AiAssist.TableReviewPrompt(table, AiAssist.DescribeDesign(design), await SchemaTextAsync(profile, database, schema, token));
        }, profile, database);
    }

    [RelayCommand]
    private void ExplainDatabaseWithAi(TreeNodeViewModel? node)
    {
        if (node is not { Profile: { } profile, Database: { } database }) return;
        var schema = node.Schema ?? profile.Kind.DefaultSchema(database);
        var label = node.Kind == TreeNodeKind.Schema ? $"{database}.{schema}" : database;
        ShowAiAnswer($"Spiega «{label}»", $"{profile.Name} · {label}", profile.Kind,
            async token => AiAssist.ExplainDatabasePrompt(label, await SchemaTextAsync(profile, database, schema, token, 60_000)), profile, database);
    }

    /// <summary>Apre «Progetta tabella» e chiede all'IA i commenti mancanti; si rivedono e si salvano come ogni altra modifica.</summary>
    [RelayCommand]
    private void CommentTableWithAi(TreeNodeViewModel? node)
    {
        if (node is not { Kind: TreeNodeKind.Table, Profile: { } profile, Database: { } database, Schema: { } schema }) return;
        OpenDesigner(profile, database, schema, node.Name);
        if (SelectedTab is TableDesignerViewModel designer) designer.SuggestCommentsWhenLoaded();
    }
}
