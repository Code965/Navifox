using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Navifox.App.Services;
using Navifox.Core.Models;

namespace Navifox.App.Views;

/// <summary>
/// Finestra (non modale) con la risposta dell'IA che arriva man mano: revisione di una tabella, spiegazione del database,
/// query lente e blocchi del Server Monitor. L'SQL proposto non viene mai eseguito: si copia o si apre in una nuova query.
/// </summary>
public sealed class AiAnswerWindow : Window
{
    // Le risposte arrivano in Markdown: titoli, grassetti, elenchi e blocchi di codice vengono mostrati formattati.
    private readonly Navifox.App.Controls.MarkdownView _text = new();
    private readonly TextBlock _status = new() { FontSize = 11.5, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _openSql = new() { Content = "Apri l'SQL in una nuova query", IsVisible = false };
    private readonly Button _copy = new() { Content = "Copia" };
    private readonly Button _stop = new() { Content = "Interrompi" };
    private readonly CancellationTokenSource _cancel = new();
    private string _answer = string.Empty;

    public AiAnswerWindow() : this("", "", (_, _) => Task.FromResult(string.Empty), null) { }

    /// <param name="run">Costruisce la richiesta e la invia; riceve la funzione per mostrare il testo parziale.</param>
    /// <param name="openSql">Apre l'SQL estratto dalla risposta in una nuova scheda Query (null = pulsante nascosto).</param>
    public AiAnswerWindow(string title, string subtitle, Func<Action<string>, CancellationToken, Task<string>> run, Action<string>? openSql)
    {
        Title = title;
        Width = 760;
        Height = 640;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var header = new StackPanel { Spacing = 3, Margin = new Thickness(18, 14, 18, 8) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock
        {
            Text = $"Risposta di {SqlAssistant.Description}. Vengono inviati struttura e testo SQL, non i dati delle righe. Controlla sempre le proposte prima di usarle.",
            FontSize = 11, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        });

        var close = new Button { Content = "Chiudi" };
        close.Click += (_, _) => Close();
        _stop.Click += (_, _) => _cancel.Cancel();
        _copy.Click += async (_, _) =>
        {
            try { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(_text.PlainText); _status.Text = "Risposta copiata."; }
            catch (Exception exception) { _status.Text = $"Impossibile copiare: {exception.Message}"; }
        };
        _openSql.Click += (_, _) => { if (SqlAssistant.ExtractSql(_answer) is { Length: > 0 } sql) openSql?.Invoke(sql); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_stop);
        buttons.Children.Add(_openSql);
        buttons.Children.Add(_copy);
        buttons.Children.Add(close);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(18, 8, 18, 14), ColumnSpacing = 10 };
        footer.Children.Add(_status);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var body = new ScrollViewer
        {
            Content = _text, Padding = new Thickness(18, 4, 18, 8), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(body);
        Content = root;

        Closed += (_, _) => _cancel.Cancel();
        Opened += async (_, _) => await RunAsync(run, openSql is not null, body);
    }

    private async Task RunAsync(Func<Action<string>, CancellationToken, Task<string>> run, bool canOpenSql, ScrollViewer body)
    {
        _status.Text = "Sto pensando…";
        _copy.IsEnabled = false;
        try
        {
            _answer = await run(partial => Dispatcher.UIThread.Post(() =>
            {
                _answer = partial;
                _text.Markdown = partial;
                _status.Text = "Sto scrivendo…";
            }), _cancel.Token);
            _text.Markdown = _answer;
            _status.Text = "Risposta completa.";
        }
        catch (OperationCanceledException) { _status.Text = "Richiesta interrotta."; }
        catch (SqlAssistantException exception) { _text.Markdown = exception.Message; _status.Text = "L'assistente non ha risposto."; }
        catch (Exception exception) { _text.Markdown = $"Errore: {exception.Message}"; _status.Text = "L'assistente non ha risposto."; }
        finally
        {
            _stop.IsVisible = false;
            _copy.IsEnabled = _answer.Length > 0;
            _openSql.IsVisible = canOpenSql && SqlAssistant.ExtractSql(_answer) is { Length: > 0 };
            body.ScrollToHome();
        }
    }

    /// <summary>Apre la finestra sopra quella principale; la richiesta parte subito.</summary>
    public static void Open(string title, string subtitle, Func<Action<string>, CancellationToken, Task<string>> run, Action<string>? openSql = null)
    {
        var window = new AiAnswerWindow(title, subtitle, run, openSql);
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner }) window.Show(owner);
        else window.Show();
    }

    /// <summary>Richiesta standard: si controlla la configurazione e si invia il testo al fornitore scelto.</summary>
    public static Func<Action<string>, CancellationToken, Task<string>> Ask(DatabaseKind kind, Func<CancellationToken, Task<string>> buildPrompt) =>
        async (onText, token) =>
        {
            if (!SqlAssistant.IsConfigured)
                throw new SqlAssistantException($"L'assistente non è configurato: {SqlAssistant.MissingConfiguration(SqlAssistant.Current)}. Apri Strumenti › Opzioni › Assistente SQL oppure scegli il modello dalla chat AI.");
            var prompt = await buildPrompt(token);
            return await Task.Run(() => SqlAssistant.AskAsync(prompt, kind, null, onText, token), token);
        };
}
