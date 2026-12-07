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
    private Flyout? _modelFlyout;

    public AssistantChatView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Observe(DataContext as AssistantChatViewModel);
        AttachedToVisualTree += (_, _) => Observe(DataContext as AssistantChatViewModel);
        DetachedFromVisualTree += (_, _) => Observe(null);
        Composer.AddHandler(KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);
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
        if (_model is not null) _model.Messages.CollectionChanged -= OnMessagesChanged;
        foreach (var message in _observed) message.PropertyChanged -= OnMessageChanged;
        _observed.Clear();
        _model = model;
        if (model is null) return;
        model.Messages.CollectionChanged += OnMessagesChanged;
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

    private async void OnShowModels(object? sender, RoutedEventArgs e)
    {
        if (_model is not { } model) return;
        var provider = model.Provider;
        if (model.Models.Count == 0)
        {
            if (model.LoadModelsCommand.CanExecute(null)) await model.LoadModelsCommand.ExecuteAsync(null);
            else if (model.IsLoadingModels && model.LoadModelsCommand.ExecutionTask is { } pending) await pending;
        }
        if (!IsEffectivelyVisible || _model != model || model.Provider != provider || model.Models.Count == 0) return;
        _modelFlyout?.Hide();
        var choices = new StackPanel { Spacing = 2 };
        var flyout = new Flyout { Content = new ScrollViewer { Content = choices, MaxHeight = 320, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        foreach (var name in model.Models)
        {
            var button = new Button { Content = name, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left, MinWidth = 240 };
            button.Click += (_, _) => { model.Model = name; flyout.Hide(); Composer.Focus(); };
            choices.Children.Add(button);
        }
        _modelFlyout = flyout;
        flyout.ShowAt(ModelPicker);
    }

    private async void OnCopyMessage(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ChatMessageViewModel message } || string.IsNullOrEmpty(message.Text)) return;
        try { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(message.Text); }
        catch (Exception exception) { if (_model is not null) _model.Status = $"Impossibile copiare: {exception.Message}"; }
    }
}
