using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;

namespace Navifox.App.ViewModels;

public partial class ChatMessageViewModel(string speaker, string text, bool isUser) : ObservableObject
{
    public string Speaker { get; } = speaker;
    public bool IsUser { get; } = isUser;
    [ObservableProperty] private string _text = text;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;
    public bool HasStatus => !string.IsNullOrEmpty(Status);
    [ObservableProperty] private bool _isError;
}

public partial class AssistantChatViewModel : ObservableObject, IDisposable
{
    private readonly IAssistantChatClient _client;
    private readonly Func<CancellationToken, Task<string?>> _context;
    private readonly Func<Task> _configure;
    private readonly Action<Action> _dispatch;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly List<AssistantChatMessage> _history = [];
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _modelRequest;
    private bool _syncing;
    private bool _disposed;

    public AssistantChatViewModel(IAssistantChatClient client,
        Func<CancellationToken, Task<string?>>? context = null, Func<Task>? configure = null,
        Action<Action>? dispatch = null, AppSettings? settings = null, Action? save = null)
    {
        _client = client;
        _context = context ?? (_ => Task.FromResult<string?>(null));
        _configure = configure ?? (() => Task.CompletedTask);
        _dispatch = dispatch ?? (action => { if (Dispatcher.UIThread.CheckAccess()) action(); else Dispatcher.UIThread.Post(action); });
        _settings = settings ?? AppSettings.Current;
        _save = save ?? _settings.Save;
        _provider = SqlAssistant.Provider(_settings.AssistantProvider);
        _model = SavedModel(_provider);
        AddCurrentModel();
        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    public IReadOnlyList<AssistantProvider> Providers => SqlAssistant.Providers;
    public ObservableCollection<string> Models { get; } = [];
    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];
    public event Action? CloseRequested;
    public bool IsEmpty => Messages.Count == 0;
    public bool CanChooseModel => !IsBusy && !IsLoadingModels;
    public string DestinationHint => Provider.IsLocal ? "Messaggi inviati al modello locale configurato."
        : $"Messaggi inviati a {Provider.Name}.";

    [ObservableProperty] private AssistantProvider _provider;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _model;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _draft = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseModel))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(NewChatCommand), nameof(LoadModelsCommand), nameof(ConfigureCommand))]
    private bool _isBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseModel))]
    [NotifyCanExecuteChangedFor(nameof(LoadModelsCommand), nameof(SendCommand), nameof(ConfigureCommand))]
    private bool _isLoadingModels;
    [ObservableProperty] private bool _includeContext;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;
    public bool HasStatus => !string.IsNullOrEmpty(Status);

    private string SavedModel(AssistantProvider provider) => _settings.AssistantModels.TryGetValue(provider.Name, out var model)
        ? model : provider.DefaultModel ?? string.Empty;

    partial void OnProviderChanged(AssistantProvider value)
    {
        if (_syncing) return;
        _modelRequest?.Cancel();
        _syncing = true;
        Models.Clear();
        Model = SavedModel(value);
        AddCurrentModel();
        _syncing = false;
        _settings.AssistantProvider = value.Name;
        _save();
        Status = string.Empty;
        OnPropertyChanged(nameof(DestinationHint));
    }

    partial void OnModelChanged(string value)
    {
        if (!_syncing) _settings.AssistantModels[Provider.Name] = value?.Trim() ?? string.Empty;
    }

    private void AddCurrentModel()
    {
        if (!string.IsNullOrWhiteSpace(Model) && !Models.Contains(Model)) Models.Insert(0, Model);
    }

    public void RefreshConfiguration()
    {
        if (IsBusy || _disposed) return;
        var provider = SqlAssistant.Provider(_settings.AssistantProvider);
        var changed = Provider != provider;
        if (changed) _modelRequest?.Cancel();
        _syncing = true;
        Provider = provider;
        if (changed) Models.Clear();
        Model = SavedModel(Provider);
        AddCurrentModel();
        _syncing = false;
        OnPropertyChanged(nameof(DestinationHint));
    }

    private bool CanSend() => !_disposed && !IsBusy && !IsLoadingModels && !string.IsNullOrWhiteSpace(Draft) && !string.IsNullOrWhiteSpace(Model);
    private bool CanConfigure() => !_disposed && !IsBusy && !IsLoadingModels;
    private bool CanNewChat() => !_disposed && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (!CanSend()) return;
        var prompt = Draft.Trim();
        var provider = Provider;
        var model = Model.Trim();
        var includeContext = IncludeContext;
        _settings.AssistantProvider = provider.Name;
        _settings.AssistantModels[provider.Name] = model;
        _save();
        AddCurrentModel();
        Draft = string.Empty;
        Status = string.Empty;
        IsBusy = true;
        Messages.Add(new ChatMessageViewModel("Tu", prompt, true));
        var answer = new ChatMessageViewModel($"{provider.Name} · {model}", string.Empty, false) { Status = "Sto rispondendo…" };
        Messages.Add(answer);
        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var context = includeContext ? await _context(request.Token) : null;
            if (includeContext && string.IsNullOrWhiteSpace(context))
                throw new SqlAssistantException("Seleziona un database o una query per condividere il contesto, oppure togli la spunta.");
            request.Token.ThrowIfCancellationRequested();
            var history = _history.Append(new AssistantChatMessage("user", prompt)).ToArray();
            var text = await _client.SendAsync(provider, model, history, context, partial => _dispatch(() =>
            {
                if (_request == request && !request.IsCancellationRequested && !_disposed) answer.Text = partial;
            }), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text)) throw new SqlAssistantException("Il modello non ha restituito una risposta testuale.");
            answer.Text = text;
            answer.Status = includeContext ? "Schema e query condivisi" : string.Empty;
            _history.Add(new AssistantChatMessage("user", prompt));
            _history.Add(new AssistantChatMessage("assistant", text));
        }
        catch (OperationCanceledException)
        {
            answer.Status = request.IsCancellationRequested ? "Risposta interrotta" : "Tempo di attesa esaurito. Riprova.";
            if (!_disposed && string.IsNullOrEmpty(Draft)) Draft = prompt;
        }
        catch (Exception exception)
        {
            answer.Status = exception.Message;
            answer.IsError = true;
            if (!_disposed && string.IsNullOrEmpty(Draft)) Draft = prompt;
        }
        finally
        {
            _request = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Stop() => _request?.Cancel();

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    [RelayCommand(CanExecute = nameof(CanNewChat))]
    private void NewChat()
    {
        _history.Clear();
        Messages.Clear();
        Draft = Status = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanConfigure))]
    private async Task ConfigureAsync()
    {
        await _configure();
        RefreshConfiguration();
    }

    [RelayCommand(CanExecute = nameof(CanConfigure))]
    private async Task LoadModelsAsync()
    {
        var provider = Provider;
        using var request = new CancellationTokenSource();
        _modelRequest = request;
        IsLoadingModels = true;
        Status = "Caricamento modelli…";
        try
        {
            var models = await _client.ListModelsAsync(provider, request.Token);
            if (_disposed || Provider != provider || request.IsCancellationRequested) return;
            Models.Clear();
            foreach (var model in models.Distinct(StringComparer.OrdinalIgnoreCase)) Models.Add(model);
            AddCurrentModel();
            Status = models.Count == 0 ? "Nessun modello disponibile. Puoi scriverne il nome." : $"{models.Count} modelli disponibili";
        }
        catch (OperationCanceledException) { if (!_disposed) Status = string.Empty; }
        catch (Exception exception) { if (!_disposed) Status = exception.Message; }
        finally { _modelRequest = null; IsLoadingModels = false; }
    }

    public void Dispose()
    {
        _disposed = true;
        _request?.Cancel();
        _modelRequest?.Cancel();
    }
}
