using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Navifox.App.Services;

namespace Navifox.App.Controls;

/// <summary>
/// Mostra un testo Markdown formattato (titoli, grassetti, corsivi, codice, elenchi, citazioni, tabelle, link),
/// con i colori del tema. Si aggiorna mentre il testo arriva (risposte in streaming).
/// </summary>
public sealed class MarkdownView : Decorator
{
    public static readonly StyledProperty<string?> MarkdownProperty = AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    private const string MonoFont = "Cascadia Mono,Consolas,Menlo,monospace";
    private readonly StackPanel _panel = new() { Spacing = 8 };
    private bool _renderPending;

    static MarkdownView() => MarkdownProperty.Changed.AddClassHandler<MarkdownView>((view, _) => view.ScheduleRender());

    public MarkdownView() => Child = _panel;

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    // Durante lo streaming il testo cambia molte volte al secondo: si ridisegna una volta per giro del dispatcher.
    private void ScheduleRender()
    {
        if (_renderPending) return;
        _renderPending = true;
        Dispatcher.UIThread.Post(() => { _renderPending = false; Render(); }, DispatcherPriority.Background);
    }

    private void Render()
    {
        _panel.Children.Clear();
        foreach (var block in MarkdownDocument.Parse(Markdown)) _panel.Children.Add(Block(block));
    }

    private Control Block(MarkdownBlock block) => block switch
    {
        MarkdownHeading heading => Heading(heading),
        MarkdownParagraph paragraph => Text(paragraph.Inlines),
        MarkdownListItem item => ListItem(item),
        MarkdownCode code => CodeBlock(code),
        MarkdownQuote quote => Quote(quote),
        MarkdownTable table => Table(table),
        _ => Rule(),
    };

    private SelectableTextBlock Text(IReadOnlyList<MarkdownInline> inlines, double fontSize = 13, FontWeight? weight = null)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = fontSize, LineHeight = fontSize * 1.6 };
        if (weight is { } w) text.FontWeight = w;
        text.Inlines = new InlineCollection();
        foreach (var inline in inlines) text.Inlines.Add(Inline(inline));
        return text;
    }

    private Inline Inline(MarkdownInline inline)
    {
        if (inline.LineBreak) return new LineBreak();
        if (inline.Style.HasFlag(MarkdownStyle.Link) && inline.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var link = new TextBlock { Text = inline.Text, Cursor = new Cursor(StandardCursorType.Hand), TextDecorations = TextDecorations.Underline };
            ToolTip.SetTip(link, url);
            link.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentBrush"));
            link.PointerPressed += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher) await launcher.LaunchUriAsync(uri);
            };
            return new InlineUIContainer(link) { BaselineAlignment = BaselineAlignment.TextBottom };
        }
        var run = new Run(inline.Text);
        if (inline.Style.HasFlag(MarkdownStyle.Bold)) run.FontWeight = FontWeight.SemiBold;
        if (inline.Style.HasFlag(MarkdownStyle.Italic)) run.FontStyle = FontStyle.Italic;
        if (inline.Style.HasFlag(MarkdownStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;
        if (inline.Style.HasFlag(MarkdownStyle.Link)) run.TextDecorations = TextDecorations.Underline;
        if (inline.Style.HasFlag(MarkdownStyle.Code))
        {
            run.FontFamily = new FontFamily(MonoFont);
            run.FontSize = 12;
            run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("InsetBrush"));
            run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("AccentBrush"));
        }
        return run;
    }

    private Control Heading(MarkdownHeading heading)
    {
        var size = heading.Level switch { 1 => 18.0, 2 => 16.0, 3 => 14.5, _ => 13.5 };
        var text = Text(heading.Inlines, size, heading.Level <= 2 ? FontWeight.Bold : FontWeight.SemiBold);
        text.Margin = new Thickness(0, heading.Level <= 2 ? 6 : 2, 0, 0);
        return text;
    }

    private Control ListItem(MarkdownListItem item)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(4 + item.Depth * 18, -4, 0, 0) };
        var marker = new TextBlock
        {
            Text = item.Marker, FontSize = 13, LineHeight = 13 * 1.6, MinWidth = item.Marker == "•" ? 14 : 20,
            FontWeight = item.Marker == "•" ? FontWeight.Bold : FontWeight.SemiBold, Margin = new Thickness(0, 0, 4, 0),
        };
        marker.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentBrush"));
        var content = Text(item.Inlines);
        Grid.SetColumn(content, 1);
        grid.Children.Add(marker);
        grid.Children.Add(content);
        return grid;
    }

    private Control CodeBlock(MarkdownCode code)
    {
        var border = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), ClipToBounds = true };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("InsetBrush"));
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(10, 4, 4, 0) };
        var language = new TextBlock { Text = string.IsNullOrEmpty(code.Language) ? "codice" : code.Language.ToLowerInvariant(), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        language.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("MutedTextBrush"));
        var copy = new Button { Classes = { "icon-button" }, Content = new NfIcon { Kind = "copy", Width = 13, Height = 13 } };
        ToolTip.SetTip(copy, "Copia codice");
        Avalonia.Automation.AutomationProperties.SetName(copy, "Copia codice");
        copy.Click += async (_, _) =>
        {
            try { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(code.Code); }
            catch (Exception) { /* appunti non disponibili: niente da fare */ }
        };
        Grid.SetColumn(copy, 1);
        header.Children.Add(language);
        header.Children.Add(copy);

        var body = new SelectableTextBlock { Text = code.Code, FontFamily = new FontFamily(MonoFont), FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(12, 2, 12, 10) };
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(scroll);
        border.Child = stack;
        return border;
    }

    private Control Quote(MarkdownQuote quote)
    {
        var border = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2) };
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("AccentBrush"));
        var stack = new StackPanel { Spacing = 6 };
        foreach (var block in quote.Blocks)
        {
            var control = Block(block);
            if (control is SelectableTextBlock text) text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("SecondaryTextBrush"));
            stack.Children.Add(control);
        }
        border.Child = stack;
        return border;
    }

    private Control Rule()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 4) };
        line.Bind(Border.BackgroundProperty, this.GetResourceObservable("BorderBrush"));
        return line;
    }

    private Control Table(MarkdownTable table)
    {
        var columns = Math.Max(table.Header.Count, table.Rows.Count == 0 ? 0 : table.Rows.Max(r => r.Count));
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>> { table.Header };
        rows.AddRange(table.Rows);
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < columns; c++)
            {
                var inlines = c < rows[r].Count ? rows[r][c] : [];
                var text = Text(inlines, 12.5, r == 0 ? FontWeight.SemiBold : null);
                text.TextWrapping = TextWrapping.NoWrap;
                var cell = new Border { Child = text, Padding = new Thickness(8, 4), BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1) };
                cell.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));
                if (r == 0) cell.Bind(Border.BackgroundProperty, this.GetResourceObservable("InsetBrush"));
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }
}
