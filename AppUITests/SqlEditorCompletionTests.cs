using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Navifox.App.Controls;
using Navifox.App.Services;
using Navifox.App.ViewModels;
using Navifox.App.Views;
using Navifox.Core.Models;
using Navifox.Dialects;
using Xunit;

namespace Navifox.AppUITests;

public sealed class SqlEditorCompletionTests
{
    private sealed class Source(DatabaseKind kind) : ISqlCompletionSource
    {
        public SchemaModel? Schema { get; } = new(new Dictionary<string, IReadOnlyList<ColumnInfo>> { ["Bacheca"] = [new ColumnInfo("titolo", "nvarchar", true)] }, [], new HashSet<string>());
        public IReadOnlyList<string> OtherNames => [];
        public DatabaseKind? Dialect => kind;
        public IReadOnlyList<DatabaseObjectInfo> Routines => [new DatabaseObjectInfo("usp_findUser", "PROCEDURE", Identity: "@user_id int, @trovato bit OUTPUT")];
    }

    private static string[] Suggest(string marked, DatabaseKind kind = DatabaseKind.SqlServer)
    {
        var editor = new SqlEditor { CompletionSource = new Source(kind), Text = marked.Replace("|", "") };
        editor.CaretOffset = marked.IndexOf('|');
        return [.. editor.SuggestionsAtCaret().Select(item => item.Text)];
    }

    [AvaloniaFact]
    public void ParameterTypesAreSuggested()
    {
        var items = Suggest("CREATE OR ALTER PROCEDURE [dbo].[usp_insertBacheca]\n  @nome VARCH|\nAS\nBEGIN\n  SELECT 1;\nEND");
        Assert.Contains("VARCHAR", items);
        Assert.Contains("NVARCHAR(MAX)", items);
        Assert.DoesNotContain("SELECT", items);
    }

    [AvaloniaFact]
    public void VariablesRoutinesTablesAndColumnsAreSuggested()
    {
        Assert.Equal("@nome", Suggest("CREATE PROC p @nome INT AS SELECT @n|")[0]);
        Assert.Contains("@@ROWCOUNT", Suggest("SELECT @@|"));
        Assert.Empty(Suggest("CREATE PROC p @n|"));
        Assert.Equal(["usp_findUser"], Suggest("EXEC usp|"));
        Assert.Equal(["usp_findUser"], Suggest("EXEC [dbo].|"));
        Assert.Equal(["@user_id", "@trovato"], Suggest("EXEC usp_findUser @|")[..2]);
        Assert.Contains("Bacheca", Suggest("SELECT * FROM [dbo].|"));
        Assert.Contains("titolo", Suggest("SELECT b.| FROM [dbo].[Bacheca] b"));
    }

    [AvaloniaFact]
    public void KeywordsFollowTheDialect()
    {
        Assert.Contains("DECLARE", Suggest("D|"));
        Assert.Contains("VARCHAR", Suggest("V|"));
        Assert.DoesNotContain("LIMIT", Suggest("L|"));
        Assert.Contains("LIMIT", Suggest("L|", DatabaseKind.MySql));
        Assert.DoesNotContain("DECLARE", Suggest("D|", DatabaseKind.MySql));
    }

    [AvaloniaFact]
    public void TypingInTheProcedureEditorOpensTheTypes()
    {
        var profile = new ConnectionProfile { Name = "test", Kind = DatabaseKind.SqlServer };
        var model = new SchemaObjectEditorViewModel(new DatabaseAccessService([new SqlServerDialectProvider()]), null!, profile, "todolist", "dbo", SchemaObjectKind.Routine, null,
            "CREATE PROCEDURE [dbo].[p]\n  @nome \nAS\nSELECT 1");
        var view = new SchemaObjectEditorView { DataContext = model };
        var window = new Window { Content = view, Width = 800, Height = 600 };
        try
        {
            window.Show();
            var editor = view.FindControl<SqlEditor>("Editor")!;
            Assert.Same(model, editor.CompletionSource);
            editor.CaretOffset = editor.Text.IndexOf("@nome ", StringComparison.Ordinal) + 6;
            editor.TextArea.Focus();
            foreach (var letter in "VARCH") window.KeyTextInput(letter.ToString());
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("@nome VARCH", editor.Text);
            Assert.True(editor.IsCompletionOpen);
        }
        finally { window.Close(); }
    }
}
