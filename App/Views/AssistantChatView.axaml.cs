using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Navifox.App.ViewModels;

namespace Navifox.App.Views;

public partial class AssistantChatView : UserControl
{
    private AssistantChatViewModel? _model;
    private readonly HashSet<ChatMessageViewModel> _observed = [];
    private bool _follow = true;

    public AssistantChatView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Observe(DataContext as AssistantChatViewModel);
        AttachedToVisualTree += (_, _) => Observe(DataContext as AssistantChatViewModel);
        DetachedFromVisualTree += (_, _) => Observe(null);
        Composer.AddHandler(KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);
        ModelMenu.Opened += OnModelFlyoutOpened;
        ConversationScroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.Y == 0 && e.OffsetDelta.Y != 0)
                _follow = ConversationScroll.Offset.Y >= ConversationScroll.Extent.Height - ConversationScroll.Viewport.Height - 48;
        };
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _model is null) return;
        e.Handled = true;
        if (_model.SendCommand.CanExecute(null)) _model.SendCommand.Execute(null);
    }

    private void Observe(AssistantChatViewModel? model)
    {
        if (_model is not null)
        {
            _model.Messages.CollectionChanged -= OnMessagesChanged;
            _model.ModelChosen -= OnModelChosen;
        }
        foreach (var message in _observed) message.PropertyChanged -= OnMessageChanged;
        _observed.Clear();
        _model = model;
        if (model is null) return;
        model.Messages.CollectionChanged += OnMessagesChanged;
        model.ModelChosen += OnModelChosen;
        ObserveMessages();
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems?.OfType<ChatMessageViewModel>().Any(m => m.IsUser) == true) _follow = true;
        ObserveMessages();
    }

    private void ObserveMessages()
    {
        foreach (var old in _observed.Where(m => _model?.Messages.Contains(m) != true).ToArray())
        { old.PropertyChanged -= OnMessageChanged; _observed.Remove(old); }
        foreach (var message in _model?.Messages ?? [])
            if (_observed.Add(message)) message.PropertyChanged += OnMessageChanged;
        ScrollToLatest();
    }

    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e) => ScrollToLatest();
    private void ScrollToLatest() => Dispatcher.UIThread.Post(() => { if (_follow) ConversationScroll.ScrollToEnd(); }, DispatcherPriority.Background);

    /// <summary>All'apertura del menu fornitore/modello si caricano i modelli, se non sono ancora stati letti.</summary>
    private void OnModelFlyoutOpened(object? sender, EventArgs e)
    {
        if (_model is { } model && model.Models.Count <= 1 && model.LoadModelsCommand.CanExecute(null))
            _ = model.LoadModelsCommand.ExecuteAsync(null);
    }

    private Flyout ModelMenu => (Flyout)ModelChip.Flyout!;

    private void OnModelChosen()
    {
        ModelMenu.Hide();
        Composer.Focus();
    }

    private async void OnCopyMessage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ChatMessageViewModel message } || string.IsNullOrEmpty(message.Text)) return;
        // Le risposte dell'assistente si copiano come testo pulito (senza #, ** e `), pronte da incollare ovunque.
        var text = message.IsUser ? message.Text : Navifox.App.Services.MarkdownDocument.ToPlainText(Navifox.App.Services.MarkdownDocument.Parse(message.Text));
        try { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text); }
        catch (Exception exception) { if (_model is not null) _model.Status = $"Impossibile copiare: {exception.Message}"; }
    }
}
