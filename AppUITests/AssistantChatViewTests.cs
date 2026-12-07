using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Navifox.App.Services;
using Navifox.App.ViewModels;
using Navifox.App.Views;
using Xunit;

namespace Navifox.AppUITests;

public sealed class AssistantChatViewTests
{
    [AvaloniaFact]
    public async Task IlCaricamentoSincronoDelFornitoreNonOccupaIlThreadDellaChat()
    {
        using var client = new BlockingModelsClient();
        using var model = new AssistantChatViewModel(client, settings: new AppSettings(), save: () => { });
        var view = new AssistantChatView { DataContext = model };
        var window = new Window { Content = view, Width = 420, Height = 800 };
        try
        {
            window.Show();
            var picker = view.FindControl<ComboBox>("ProviderPicker")!;
            picker.SelectedItem = SqlAssistant.Provider("Ollama (locale)");
            await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var loading = model.LoadModelsCommand.ExecutionTask!;
            Assert.True(model.IsLoadingModels);
            Assert.True(picker.IsEnabled);
            model.Draft = "Ciao";
            view.IsVisible = false;
            model.RefreshConfiguration();
            view.IsVisible = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(picker.IsEnabled);
            Assert.Equal("Ciao", view.FindControl<TextBox>("Composer")!.Text);
            model.CancelModelsCommand.Execute(null);
            await loading.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(model.IsLoadingModels);
            Assert.True(model.ConfigureCommand.CanExecute(null));
        }
        finally { client.Release.Set(); window.Close(); }
    }

    [AvaloniaFact]
    public void CambioRealeDelFornitoreERiaperturaNonBloccanoLaChatSenzaCredenziali()
    {
        using var model = new AssistantChatViewModel(new LocalFakeClient(), settings: new AppSettings(), save: () => { });
        var view = new AssistantChatView { DataContext = model };
        var window = new Window { Content = view, Width = 420, Height = 800 };
        try
        {
            window.Show();
            var picker = view.FindControl<ComboBox>("ProviderPicker")!;
            var input = view.FindControl<TextBox>("Composer")!;
            input.Text = "Ciao";
            picker.SelectedItem = SqlAssistant.Provider("Groq");
            for (var i = 0; i < 3; i++)
            {
                view.IsVisible = false;
                model.RefreshConfiguration();
                view.IsVisible = true;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal("Groq", model.Provider.Name);
            Assert.True(picker.IsEnabled);
            Assert.True(input.IsEnabled);
            Assert.Equal("Ciao", input.Text);
            Assert.True(model.NeedsKey);
            Assert.Contains("chiave API di Groq", model.ConfigurationHint);
            Assert.True(model.ConfigureCommand.CanExecute(null));
            Assert.False(model.SendCommand.CanExecute(null));
            Assert.False(model.IsBusy);
            Assert.False(model.IsLoadingModels);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(320)]
    [InlineData(420)]
    [InlineData(800)]
    public async Task ChatRealeSupportaInvioMaiuscInvioCronologiaECambioModello(double width)
    {
        var client = new LocalFakeClient();
        using var model = new AssistantChatViewModel(client, settings: new AppSettings
        { AssistantProvider = "Ollama (locale)", AssistantModels = new() { ["Ollama (locale)"] = "locale-test" } }, save: () => { });
        var view = new AssistantChatView { DataContext = model };
        var window = new Window { Content = view, Width = width, Height = 720 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var input = view.FindControl<TextBox>("Composer")!;
            Assert.True(view.FindControl<ComboBox>("ProviderPicker")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<AutoCompleteBox>("ModelPicker")!.IsEffectivelyVisible);
            input.Focus();
            model.Draft = "Prima riga";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.Equal(0, client.Calls);
            Assert.Contains('\n', model.Draft);
            model.Draft = "Domanda uno";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await model.SendCommand.ExecutionTask!;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, client.Calls);
            Assert.Equal(2, model.Messages.Count);
            Assert.Equal("Risposta locale", model.Messages[1].Text);
            Assert.Empty(input.Text!);
            model.Draft = "Domanda due";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await model.SendCommand.ExecutionTask!;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, client.LastHistoryCount);
            await model.LoadModelsCommand.ExecuteAsync(null);
            var picker = view.FindControl<AutoCompleteBox>("ModelPicker")!;
            picker.Text = "altro-modello";
            Assert.Equal("altro-modello", model.Model);
            model.NewChatCommand.Execute(null);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(model.IsEmpty);
            Assert.True(double.IsFinite(view.Bounds.Width));
            Assert.True(input.Bounds.Height > 0);
        }
        finally { window.Close(); }
    }

    private sealed class LocalFakeClient : IAssistantChatClient
    {
        public int Calls { get; private set; }
        public int LastHistoryCount { get; private set; }
        public Task<string> SendAsync(AssistantProvider provider, string model, IReadOnlyList<AssistantChatMessage> messages,
            string? context, Action<string> onText, CancellationToken cancellationToken)
        {
            Calls++;
            LastHistoryCount = messages.Count;
            onText("Risposta");
            return Task.FromResult("Risposta locale");
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(AssistantProvider provider, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(["locale-test", "altro-modello"]);
    }

    private sealed class BlockingModelsClient : IAssistantChatClient, IDisposable
    {
        public ManualResetEventSlim Release { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<string>> ListModelsAsync(AssistantProvider provider, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            Release.Wait(TimeSpan.FromSeconds(10));
            return Task.FromResult<IReadOnlyList<string>>(["modello-locale"]);
        }
        public Task<string> SendAsync(AssistantProvider provider, string model, IReadOnlyList<AssistantChatMessage> messages,
            string? context, Action<string> onText, CancellationToken cancellationToken) => Task.FromResult("Risposta fittizia");
        public void Dispose() => Release.Set();
    }
}
