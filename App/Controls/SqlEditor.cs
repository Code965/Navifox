using System.Text.RegularExpressions;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using Navifox.Core;
using Navifox.Core.Models;

namespace Navifox.App.Controls;

/// <summary>Fonte dei suggerimenti: tabelle e colonne dello schema corrente.</summary>
public interface ISqlCompletionSource
{
    SchemaModel? Schema { get; }
    IReadOnlyList<string> OtherNames { get; }
    /// <summary>Database corrente (per «database.» → tabelle).</summary>
    string? CurrentDatabase => null;
    /// <summary>Dialetto della connessione: decide tipi, parole chiave e funzioni proposti (null = generico).</summary>
    DatabaseKind? Dialect => null;
    /// <summary>Procedure e funzioni dello schema corrente (per EXEC).</summary>
    IReadOnlyList<DatabaseObjectInfo> Routines => [];
    /// <summary>Schema di un altro database, caricato su richiesta (null se non disponibile).</summary>
    Task<SchemaModel?> GetSchemaForAsync(string database) => Task.FromResult<SchemaModel?>(null);
}

/// <summary>
/// Editor SQL Navifox: evidenziazione sintattica e autocompletamento contestuale
/// (parole chiave, tabelle dopo FROM/JOIN, colonne dopo «tabella.» o «alias.»). Ctrl+Spazio apre i suggerimenti.
/// </summary>
public sealed class SqlEditor : TextEditor
{
    private static readonly HashSet<string> TableContextWords = new(StringComparer.OrdinalIgnoreCase) { "FROM", "JOIN", "UPDATE", "INTO", "TABLE", "DESCRIBE", "DESC" };

    private static readonly Regex TableReference = new(
        @"\b(?:FROM|JOIN|UPDATE|INTO)\s+(?:[`""\[]?(?<schema>\w+)[`""\]]?\.)?[`""\[]?(?<table>\w+)[`""\]]?(?:\s+(?:AS\s+)?(?<alias>(?!(?:WHERE|ON|JOIN|LEFT|RIGHT|INNER|OUTER|FULL|CROSS|GROUP|ORDER|LIMIT|SET|VALUES|USING|UNION|HAVING|BEGIN|END|IF|ELSE|RETURN|EXEC|EXECUTE|DECLARE|SELECT|INSERT|UPDATE|DELETE|PRINT|FETCH|OPTION|FOR|WITH|GO|AS|OUTPUT)\b)\w+))?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private CompletionWindow? _completion;

    /// <summary>Il menu di completamento automatico è aperto (Tab ed Esc sono suoi).</summary>
    public bool IsCompletionOpen => _completion is not null;

    public SqlEditor()
    {
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace");
        FontSize = 13;
        ShowLineNumbers = true;
        WordWrap = false;
        Options.ConvertTabsToSpaces = true;
        Options.IndentationSize = 4;
        Options.HighlightCurrentLine = true;
        Options.EnableHyperlinks = false;
        TextArea.TextEntered += OnTextEntered;
        TextArea.TextEntering += OnTextEntering;
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();
        // Piegatura del codice: istruzioni su più righe, BEGIN…END, commenti /* */ e «-- region».
        _folding = FoldingManager.Install(TextArea);
        _foldTimer.Tick += (_, _) => { _foldTimer.Stop(); UpdateFoldings(); };
        TextChanged += (_, _) => { _foldTimer.Stop(); _foldTimer.Start(); };
        // In anteprima (tunnel): l'area di testo gestirebbe Tab (rientro) e le frecce prima di noi.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            AddCaretVertically(e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && _completion is null && TryExpandSnippet())
            e.Handled = true;
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key is Key.OemMinus or Key.Subtract or Key.OemPlus or Key.Add)
        {
            SetAllFolded(e.Key is Key.OemMinus or Key.Subtract);
            e.Handled = true;
        }
    }

    private readonly FoldingManager _folding;
    private readonly Avalonia.Threading.DispatcherTimer _foldTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public void UpdateFoldings()
    {
        if (Document is null) return;
        var folds = Navifox.Core.SqlFolding.Find(Document.Text)
            .Where(f => f.End <= Document.TextLength)
            .Select(f => new NewFolding(f.Start, f.End) { Name = f.Title })
            .ToList();
        _folding.UpdateFoldings(folds, -1);
    }

    /// <summary>Piega o espande tutte le regioni (Ctrl+Maiusc+- / Ctrl+Maiusc++).</summary>
    public void SetAllFolded(bool folded)
    {
        UpdateFoldings();
        foreach (var fold in _folding.AllFoldings) fold.IsFolded = folded;
    }

    /// <summary>Scorciatoie degli snippet personali: la parola prima del cursore + Tab viene sostituita dal testo dello snippet.</summary>
    public Func<string, string?>? SnippetLookup { get; set; }

    private bool TryExpandSnippet()
    {
        if (SnippetLookup is null || TextArea.Selection.Length > 0) return false;
        var offset = CaretOffset;
        var start = offset;
        while (start > 0 && IsIdentifier(Document.GetCharAt(start - 1))) start--;
        if (start == offset) return false;
        var body = SnippetLookup(Document.GetText(start, offset - start));
        if (body is null) return false;
        var caret = body.IndexOf("$0", StringComparison.Ordinal);
        body = body.Replace("$0", string.Empty);
        Document.Replace(start, offset - start, body);
        CaretOffset = start + (caret >= 0 ? caret : body.Length);
        return true;
    }

    /// <summary>Cursori multipli in colonna: aggiunge un cursore sulla riga sopra o sotto (Ctrl+Alt+↑/↓).
    /// Quello che digiti viene scritto su tutte le righe; Alt+trascina crea la stessa selezione col mouse.</summary>
    public void AddCaretVertically(int delta)
    {
        var area = TextArea;
        TextViewPosition anchor, active;
        if (area.Selection is RectangleSelection rectangle)
        {
            anchor = rectangle.StartPosition;
            active = rectangle.EndPosition;
        }
        else
        {
            anchor = active = area.Caret.Position;
        }
        var line = Math.Clamp(active.Line + delta, 1, Document.LineCount);
        if (line == active.Line) return;
        var column = active.VisualColumn >= 0 ? active.VisualColumn : active.Column - 1;
        var target = new TextViewPosition(line, Math.Min(column + 1, Document.GetLineByNumber(line).Length + 1), column);
        area.Selection = new RectangleSelection(area, anchor, target);
        area.Caret.Position = target;
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    private ISqlCompletionSource? _completionSource;

    public ISqlCompletionSource? CompletionSource
    {
        get => _completionSource;
        set
        {
            _completionSource = value;
            RefreshDialect();
        }
    }

    private bool IsSqlServer => CompletionSource?.Dialect == DatabaseKind.SqlServer;
    private DatabaseKind? _highlightedDialect;

    /// <summary>Da chiamare se cambia la connessione della fonte: l'evidenziazione dipende dal dialetto.</summary>
    public void RefreshDialect()
    {
        if (_highlightedDialect != CompletionSource?.Dialect) ApplyTheme();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ShowCompletion(force: true);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    // ───────────── Autocompletamento ─────────────

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;
        var c = e.Text[^1];
        if (c == '.' || c == '@' && _completion is null && IsSqlServer || (char.IsLetter(c) || c == '_') && _completion is null && CurrentWord().Length >= 1) ShowCompletion(force: false);
    }

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // Un carattere non identificativo conferma il suggerimento selezionato (come negli IDE).
        if (_completion is null || string.IsNullOrEmpty(e.Text)) return;
        var c = e.Text[0];
        if (!char.IsLetterOrDigit(c) && c != '_')
        {
            if (c == '@' && IsSqlServer) return; // «@@ROWCOUNT»
            if (c is ' ' or '\t' or '\n' or '\r') _completion.Close();
            else _completion.CompletionList.RequestInsertion(e);
        }
    }

    private string CurrentWord()
    {
        var offset = CaretOffset;
        var start = offset;
        while (start > 0 && IsIdentifier(Document.GetCharAt(start - 1))) start--;
        return Document.GetText(start, offset - start);
    }

    private static bool IsIdentifier(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void ShowCompletion(bool force)
    {
        var offset = CaretOffset;
        var wordStart = offset;
        while (wordStart > 0 && IsIdentifier(Document.GetCharAt(wordStart - 1))) wordStart--;
        // In T-SQL la chiocciola fa parte del nome di variabili e parametri.
        if (IsSqlServer) while (wordStart > 0 && Document.GetCharAt(wordStart - 1) == '@') wordStart--;
        var prefix = Document.GetText(wordStart, offset - wordStart);
        var items = BuildItems(wordStart);
        if (items.Count == 0)
        {
            // «altrodatabase.» → carica le tabelle di quel database e riapre i suggerimenti
            if (QualifierBefore(wordStart) is { } qualifier && CompletionSource is { } source
                && source.OtherNames.Contains(qualifier, StringComparer.OrdinalIgnoreCase))
                _ = ShowDatabaseTablesAsync(source, qualifier, wordStart);
            return;
        }
        if (!force && prefix.Length > 0 && !items.Any(item => item.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return;

        OpenCompletion(wordStart, offset, items, prefix);
    }

    /// <summary>
    /// Finestra di completamento moderna: riquadro arrotondato con ombra, campo in alto con il testo digitato,
    /// lettere corrispondenti evidenziate, icone colorate per tipo e dettaglio allineato a destra.
    /// </summary>
    private void OpenCompletion(int start, int end, IReadOnlyList<SqlCompletionItem> items, string? prefix = null)
    {
        _completion?.Close();
        var window = new CompletionWindow(TextArea) { StartOffset = start, EndOffset = end, CloseWhenCaretAtBeginning = true, Width = 400, MaxHeight = 360 };
        window.Classes.Add("nf-completion");
        var filter = new CompletionFilter();
        foreach (var item in items)
        {
            item.Filter = filter;
            window.CompletionList.CompletionData.Add(item);
        }
        var list = window.CompletionList;
        list.MaxHeight = 280;
        var typed = new TextBlock { Classes = { "completion-typed" } };
        var hint = new TextBlock { Classes = { "completion-hint" }, Text = "↑↓ per scegliere · Invio o Tab per inserire · Esc per chiudere" };
        var header = new Border
        {
            Classes = { "completion-search" },
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Children = { new NfIcon { Kind = "search", Width = 12, Height = 12, Classes = { "completion-search-icon" } }, typed },
            },
        };
        Grid.SetColumn(typed, 1);
        window.Child = null;
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(hint, Dock.Bottom);
        panel.Children.Add(header);
        panel.Children.Add(hint);
        panel.Children.Add(list);
        window.Child = new Border { Classes = { "completion-popup" }, Child = panel };

        void Update()
        {
            var caret = Math.Max(window.StartOffset, Math.Min(CaretOffset, Document.TextLength));
            var text = Document.GetText(window.StartOffset, caret - window.StartOffset);
            typed.Text = text.Length == 0 ? "Digita per filtrare…" : text;
            typed.Classes.Set("empty", text.Length == 0);
            filter.Prefix = text;
        }
        void OnCaret(object? sender, EventArgs e) => Update();
        TextArea.Caret.PositionChanged += OnCaret;
        window.Closed += (_, _) =>
        {
            TextArea.Caret.PositionChanged -= OnCaret;
            _completion = null;
        };
        _completion = window;
        Update();
        window.Show();
        if (!string.IsNullOrEmpty(prefix)) window.CompletionList.SelectItem(prefix);
    }

    private string? QualifierBefore(int wordStart)
    {
        if (wordStart == 0 || Document.GetCharAt(wordStart - 1) != '.') return null;
        var end = wordStart - 1;
        var start = end;
        if (start > 0 && Document.GetCharAt(start - 1) == ']')
        {
            while (start > 0 && Document.GetCharAt(start - 1) != '[') start--;
            return Document.GetText(start, end - start).TrimEnd(']');
        }
        while (start > 0 && (IsIdentifier(Document.GetCharAt(start - 1)) || Document.GetCharAt(start - 1) is '`' or '"')) start--;
        return Document.GetText(start, end - start).Trim('`', '"');
    }

    private readonly Dictionary<string, SchemaModel?> _otherSchemas = new(StringComparer.OrdinalIgnoreCase);

    private async Task ShowDatabaseTablesAsync(ISqlCompletionSource source, string database, int wordStart)
    {
        if (!_otherSchemas.TryGetValue(database, out var schema))
        {
            schema = await source.GetSchemaForAsync(database);
            _otherSchemas[database] = schema;
        }
        if (schema is null || CaretOffset < wordStart || QualifierBefore(wordStart) != database) return;
        OpenCompletion(wordStart, CaretOffset, schema.Tables.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(name => new SqlCompletionItem(name, database, schema.Views.Contains(name) ? "eye" : "table", 0)).ToList());
    }

    /// <summary>Voci proposte alla posizione del cursore (usato dai test).</summary>
    public IReadOnlyList<SqlCompletionItem> SuggestionsAtCaret()
    {
        var wordStart = CaretOffset;
        while (wordStart > 0 && IsIdentifier(Document.GetCharAt(wordStart - 1))) wordStart--;
        if (IsSqlServer) while (wordStart > 0 && Document.GetCharAt(wordStart - 1) == '@') wordStart--;
        return BuildItems(wordStart);
    }

    private IEnumerable<SqlCompletionItem> TypeItems(int rank) =>
        SqlVocabulary.Types(CompletionSource?.Dialect ?? DatabaseKind.PostgreSql).Select(type => new SqlCompletionItem(type.ToUpperInvariant(), "tipo", "column", rank));

    private IEnumerable<SqlCompletionItem> RoutineItems() =>
        (CompletionSource?.Routines ?? []).Select(routine => new SqlCompletionItem(routine.ObjectName,
            routine.Kind.Contains("PROC", StringComparison.OrdinalIgnoreCase) ? "procedura" : "funzione", "function", 0));

    /// <summary>Dopo «@»: parametri della procedura chiamata con EXEC, variabili del batch e variabili di sistema.</summary>
    private List<SqlCompletionItem> VariableItems(string text, int wordStart)
    {
        if (TSqlAnalyzer.IsDeclaring(text, wordStart)) return []; // si sta scegliendo un nome nuovo
        var items = new List<SqlCompletionItem>();
        if (TSqlAnalyzer.CalledRoutine(text, wordStart) is { ArgumentStart: true } call
            && CompletionSource?.Routines.FirstOrDefault(r => string.Equals(r.ObjectName, call.Name, StringComparison.OrdinalIgnoreCase)) is { Identity: { Length: > 0 } signature })
            foreach (var parameter in signature.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = parameter.Split(' ', 2);
                items.Add(new SqlCompletionItem(parts[0], $"parametro{(parts.Length > 1 ? " · " + parts[1] : string.Empty)}", "column", 0));
            }
        items.AddRange(TSqlAnalyzer.Variables(text, wordStart).Select(variable => new SqlCompletionItem(variable.Name, variable.Type, "column", 1)));
        items.AddRange(SqlVocabulary.SqlServerGlobals.Select(name => new SqlCompletionItem(name, "variabile di sistema", "function", 2)));
        return items.GroupBy(item => item.Text, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
    }

    private List<SqlCompletionItem> BuildItems(int wordStart)
    {
        var schema = CompletionSource?.Schema;
        var text = Document.Text;
        var items = new List<SqlCompletionItem>();
        var references = ParseReferences(text);

        if (IsSqlServer && wordStart < text.Length && text[wordStart] == '@') return VariableItems(text, wordStart);

        // «qualcosa.» → colonne della tabella o dell'alias
        if (wordStart > 0 && Document.GetCharAt(wordStart - 1) == '.')
        {
            if (IsSqlServer && TSqlAnalyzer.IsRoutinePosition(text, wordStart) && RoutineItems().ToList() is { Count: > 0 } called) return called;
            var qualifier = QualifierBefore(wordStart)!;
            var current = CompletionSource?.CurrentDatabase;
            // «database.» → tabelle del database (quello corrente subito, gli altri su richiesta)
            if (CompletionSource is { } src && src.OtherNames.Contains(qualifier, StringComparer.OrdinalIgnoreCase) && (schema is null || FindTable(schema, qualifier) is null))
            {
                if (schema is not null && string.Equals(qualifier, current, StringComparison.OrdinalIgnoreCase))
                    items.AddRange(schema.Tables.Keys.Select(name => new SqlCompletionItem(name, qualifier, schema.Views.Contains(name) ? "eye" : "table", 0)));
                else if (_otherSchemas.TryGetValue(qualifier, out var other) && other is not null)
                    items.AddRange(other.Tables.Keys.Select(name => new SqlCompletionItem(name, qualifier, other.Views.Contains(name) ? "eye" : "table", 0)));
                return items.OrderBy(item => item.Text, StringComparer.OrdinalIgnoreCase).ToList();
            }
            var table = references.TryGetValue(qualifier, out var resolved) ? resolved : qualifier;
            if (schema is not null && FindTable(schema, table) is { } columns)
            {
                items.AddRange(columns.Select(column => new SqlCompletionItem(column.Name, column.DataType + (column.IsPrimaryKey ? " · PK" : string.Empty),
                    column.IsPrimaryKey ? "key" : "column", 0)));
                return items;
            }
            // schema.tabella
            if (schema is not null) items.AddRange(schema.Tables.Keys.Select(name => new SqlCompletionItem(name, schema.Views.Contains(name) ? "vista" : "tabella", schema.Views.Contains(name) ? "eye" : "table", 0)));
            return items;
        }

        if (TSqlAnalyzer.IsTypePosition(text, wordStart))
        {
            items.AddRange(TypeItems(0));
            if (IsSqlServer) items.AddRange(new[] { "TABLE", "CURSOR" }.Select(type => new SqlCompletionItem(type, "tipo", "column", 1)));
            return items;
        }
        if (IsSqlServer && TSqlAnalyzer.IsRoutinePosition(text, wordStart) && RoutineItems().ToList() is { Count: > 0 } routines) return routines;

        var previousWord = PreviousWord(wordStart);
        var tableContext = TableContextWords.Contains(previousWord) || (previousWord.Length > 0 && text[..wordStart].TrimEnd().EndsWith(',') && LastClauseIsFrom(text[..wordStart]));
        if (schema is not null)
        {
            var tables = schema.Tables.Keys.Select(name => new SqlCompletionItem(name, CompletionSource?.CurrentDatabase ?? (schema.Views.Contains(name) ? "vista" : "tabella"),
                schema.Views.Contains(name) ? "eye" : "table", tableContext ? 0 : 2));
            items.AddRange(tables);
            if (!tableContext)
            {
                var used = references.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var table in used)
                    if (FindTable(schema, table) is { } columns)
                        items.AddRange(columns.Select(column => new SqlCompletionItem(column.Name, $"{table} · {column.DataType}", column.IsPrimaryKey ? "key" : "column", 1)));
                items.AddRange(references.Keys.Where(alias => !used.Contains(alias, StringComparer.OrdinalIgnoreCase))
                    .Select(alias => new SqlCompletionItem(alias, $"alias di {references[alias]}", "table", 1)));
            }
        }
        if (!tableContext)
        {
            items.AddRange(SqlVocabulary.Keywords(CompletionSource?.Dialect).Select(keyword => new SqlCompletionItem(keyword, "parola chiave", "keyword", 3)));
            items.AddRange(SqlVocabulary.Functions(CompletionSource?.Dialect).Select(function => new SqlCompletionItem(function, "funzione", "function", 3)));
            items.AddRange(TypeItems(4));
            if (IsSqlServer) items.AddRange(TSqlAnalyzer.Variables(text, wordStart).Select(variable => new SqlCompletionItem(variable.Name, variable.Type, "column", 4)));
        }
        // Un nome dopo FROM/JOIN/UPDATE/INTO può essere sia una tabella sia il database che la contiene.
        if (CompletionSource is { } source)
            items.AddRange(source.OtherNames.Select(name => new SqlCompletionItem(name, "database", "database", tableContext ? 1 : 4)));
        return items
            .GroupBy(item => item.Text, StringComparer.OrdinalIgnoreCase).Select(group => group.OrderBy(item => item.Rank).First())
            .OrderBy(item => item.Rank).ThenBy(item => item.Text, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IReadOnlyList<ColumnInfo>? FindTable(SchemaModel schema, string table) =>
        schema.Tables.TryGetValue(table, out var exact) ? exact
        : schema.Tables.FirstOrDefault(pair => string.Equals(pair.Key, table, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Alias → tabella (e tabella → tabella) dai FROM/JOIN/UPDATE/INTO presenti nel testo.</summary>
    private static Dictionary<string, string> ParseReferences(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in TableReference.Matches(text))
        {
            var table = match.Groups["table"].Value;
            map[table] = table;
            if (match.Groups["alias"].Success) map[match.Groups["alias"].Value] = table;
        }
        return map;
    }

    private string PreviousWord(int position)
    {
        var i = position - 1;
        while (i >= 0 && char.IsWhiteSpace(Document.GetCharAt(i))) i--;
        var end = i + 1;
        while (i >= 0 && IsIdentifier(Document.GetCharAt(i))) i--;
        return end > i + 1 ? Document.GetText(i + 1, end - i - 1) : string.Empty;
    }

    private static bool LastClauseIsFrom(string before)
    {
        var match = Regex.Matches(before, @"\b(FROM|WHERE|SELECT|SET|ON|GROUP|ORDER)\b", RegexOptions.IgnoreCase).LastOrDefault();
        return match is not null && match.Value.Equals("FROM", StringComparison.OrdinalIgnoreCase);
    }

    // ───────────── Evidenziazione ─────────────

    private void ApplyTheme()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        _highlightedDialect = CompletionSource?.Dialect;
        SyntaxHighlighting = LoadHighlighting(dark, IsSqlServer);
        Background = new SolidColorBrush(Color.Parse(dark ? "#1A1D22" : "#FFFFFF"));
        Foreground = new SolidColorBrush(Color.Parse(dark ? "#E9E7E4" : "#1D1B19"));
        LineNumbersForeground = new SolidColorBrush(Color.Parse(dark ? "#5C626B" : "#B5AEA6"));
        TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.Parse(dark ? "#22262C" : "#FAF8F5"));
        TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);
        TextArea.SelectionBrush = new SolidColorBrush(Color.Parse(dark ? "#5A2E14" : "#FFD9C2"));
        TextArea.SelectionForeground = null;
        TextArea.Caret.CaretBrush = new SolidColorBrush(Color.Parse(dark ? "#FF7A2F" : "#E8590C"));
    }

    private static readonly string[] TSqlWords =
    [
        "DECLARE", "EXEC", "EXECUTE", "RETURN", "RETURNS", "WHILE", "BREAK", "CONTINUE", "PRINT", "GO", "USE", "TOP", "OUTPUT", "OUT", "READONLY", "NOCOUNT", "XACT_ABORT", "OFF",
        "TRY", "CATCH", "THROW", "RAISERROR", "TRAN", "SAVE", "PROC", "MERGE", "MATCHED", "APPLY", "OVER", "PARTITION", "PIVOT", "UNPIVOT", "EXCEPT", "INTERSECT",
        "FETCH", "NEXT", "ROWS", "ONLY", "CURSOR", "OPEN", "CLOSE", "DEALLOCATE", "FOR", "OPTION", "RECOMPILE", "IDENTITY", "WAITFOR", "DELAY", "GOTO", "AFTER", "INSTEAD", "OF",
        .. SqlVocabulary.Types(DatabaseKind.SqlServer).Where(type => !type.Contains('(')).Select(type => type.ToUpperInvariant())
            .Except(["INT", "BIGINT", "VARCHAR", "CHAR", "DATETIME", "DATE", "DECIMAL", "NUMERIC"]),
    ];

    private static IHighlightingDefinition LoadHighlighting(bool dark, bool sqlServer)
    {
        string keyword = dark ? "#FF8A47" : "#C2410C", literal = dark ? "#6FD39A" : "#2E7D4F", number = dark ? "#B896FF" : "#7B4FC8",
            comment = dark ? "#7A8089" : "#9BA1A9", identifier = dark ? "#C9CDD2" : "#3D3934", function = dark ? "#FFB07F" : "#9A3412";
        var words = string.Join("", new[]
        {
            "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "NULL", "IS", "IN", "LIKE", "ILIKE", "BETWEEN", "EXISTS", "AS", "ON", "USING", "JOIN", "INNER", "LEFT", "RIGHT",
            "FULL", "OUTER", "CROSS", "GROUP", "BY", "ORDER", "HAVING", "LIMIT", "OFFSET", "DISTINCT", "UNION", "ALL", "INSERT", "INTO", "VALUES", "UPDATE", "SET",
            "DELETE", "CREATE", "ALTER", "DROP", "TRUNCATE", "TABLE", "INDEX", "VIEW", "DATABASE", "SCHEMA", "PRIMARY", "FOREIGN", "KEY", "REFERENCES", "DEFAULT",
            "CONSTRAINT", "UNIQUE", "CHECK", "CASE", "WHEN", "THEN", "ELSE", "END", "ASC", "DESC", "WITH", "RETURNING", "EXPLAIN", "SHOW", "DESCRIBE", "BEGIN",
            "COMMIT", "ROLLBACK", "TRANSACTION", "IF", "TRUE", "FALSE", "CASCADE", "ENGINE", "CHARSET", "COLLATE", "AUTO_INCREMENT", "INT", "INTEGER", "BIGINT",
            "VARCHAR", "CHAR", "TEXT", "DATETIME", "TIMESTAMP", "DATE", "DECIMAL", "NUMERIC", "BOOLEAN", "JSON", "JSONB", "SERIAL", "GRANT", "REVOKE", "PROCEDURE", "FUNCTION", "TRIGGER",
        }.Concat(sqlServer ? TSqlWords : []).Select(word => $"<Word>{word}</Word>"));
        var functions = string.Join("", new[] { "COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE", "NULLIF", "CAST", "CONCAT", "LOWER", "UPPER", "TRIM", "LENGTH", "SUBSTRING",
            "REPLACE", "ROUND", "NOW", "EXTRACT", "GROUP_CONCAT", "STRING_AGG", "IFNULL", "DATE_FORMAT", "TO_CHAR" }
            .Concat(sqlServer ? SqlVocabulary.Functions(DatabaseKind.SqlServer).Select(f => f.Split('(')[0]).Where(f => f is not ("LEFT" or "RIGHT" or "CURRENT_TIMESTAMP")) : [])
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(word => $"<Word>{word}</Word>"));
        // In T-SQL «#» introduce le tabelle temporanee, la barra rovesciata è un carattere qualunque e [nome] è un identificatore.
        var hashComment = sqlServer ? string.Empty : """<Span color="Comment" begin="\#" />""";
        var stringEscape = sqlServer ? string.Empty : """<RuleSet><Span begin="\\" end="." /></RuleSet>""";
        var brackets = sqlServer ? """<Span color="Identifier"><Begin>\[</Begin><End>\]</End></Span><Rule color="Variable">@@?\w+</Rule>""" : string.Empty;
        var xshd = $"""
            <SyntaxDefinition name="NaviFoxSQL" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="Comment" foreground="{comment}" fontStyle="italic" />
              <Color name="String" foreground="{literal}" />
              <Color name="Identifier" foreground="{identifier}" />
              <Color name="Keyword" foreground="{keyword}" fontWeight="bold" />
              <Color name="Function" foreground="{function}" />
              <Color name="Variable" foreground="{literal}" />
              <Color name="Number" foreground="{number}" />
              <RuleSet ignoreCase="true">
                <Span color="Comment" begin="--" />
                {hashComment}
                <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
                <Span color="String"><Begin>'</Begin><End>'</End>{stringEscape}</Span>
                <Span color="Identifier"><Begin>`</Begin><End>`</End></Span>
                <Span color="Identifier"><Begin>"</Begin><End>"</End></Span>
                {brackets}
                <Keywords color="Keyword">{words}</Keywords>
                <Keywords color="Function">{functions}</Keywords>
                <Rule color="Number">\b\d+(\.\d+)?\b</Rule>
              </RuleSet>
            </SyntaxDefinition>
            """;
        using var reader = XmlReader.Create(new StringReader(xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}

/// <summary>Testo digitato nella finestra di completamento (le voci evidenziano le lettere corrispondenti).</summary>
public sealed class CompletionFilter
{
    private string _prefix = string.Empty;
    public event Action? Changed;
    public string Prefix
    {
        get => _prefix;
        set
        {
            if (_prefix == value) return;
            _prefix = value;
            Changed?.Invoke();
        }
    }
}

/// <summary>Voce dell'elenco di completamento: icona colorata per tipo, nome con le lettere digitate evidenziate, dettaglio a destra.</summary>
public sealed class SqlCompletionItem(string text, string description, string icon, int rank) : ICompletionData
{
    private Grid? _content;
    private TextBlock? _name;

    public string Text { get; } = text;
    public int Rank { get; } = rank;
    public string Detail { get; } = description;
    /// <summary>Nessun suggerimento a comparsa: il dettaglio è già nella riga.</summary>
    public object? Description => null;
    public double Priority => -Rank;
    public Avalonia.Media.IImage? Image => null;
    public CompletionFilter? Filter { get; set; }

    public object Content => _content ??= BuildContent();

    private Grid BuildContent()
    {
        _name = new TextBlock { Classes = { "completion-name" } };
        var detail = new TextBlock { Text = Detail, Classes = { "completion-detail" } };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children =
            {
                new NfIcon { Kind = icon, Width = 14, Height = 14, Classes = { "completion-icon", "kind-" + icon } },
                _name,
                detail,
            }
        };
        Grid.SetColumn(_name, 1);
        Grid.SetColumn(detail, 2);
        UpdateName();
        if (Filter is { } filter)
        {
            filter.Changed += UpdateName;
            grid.DetachedFromVisualTree += (_, _) => filter.Changed -= UpdateName;
            grid.AttachedToVisualTree += (_, _) => { filter.Changed -= UpdateName; filter.Changed += UpdateName; UpdateName(); };
        }
        return grid;
    }

    private void UpdateName()
    {
        if (_name is null) return;
        var prefix = Filter?.Prefix ?? string.Empty;
        var index = prefix.Length == 0 ? -1 : Text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        _name.Inlines ??= [];
        _name.Inlines.Clear();
        if (index < 0)
        {
            _name.Inlines.Add(new Avalonia.Controls.Documents.Run(Text));
            return;
        }
        if (index > 0) _name.Inlines.Add(new Avalonia.Controls.Documents.Run(Text[..index]));
        _name.Inlines.Add(new Avalonia.Controls.Documents.Run(Text.Substring(index, prefix.Length)) { Classes = { "completion-match" } });
        if (index + prefix.Length < Text.Length) _name.Inlines.Add(new Avalonia.Controls.Documents.Run(Text[(index + prefix.Length)..]));
    }

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, Text);
}
