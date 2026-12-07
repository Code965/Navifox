using System.Threading.Channels;
using Navifox.App.Services;
using Navifox.App.ViewModels;
using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    [Fact]
    public void SenzaChiaveLaChatSpiegaCosaMancaPrimaDiInviare()
    {
        using var chat = new AssistantChatViewModel(new PendingModelsClient(), settings: new AppSettings(), save: () => { });
        chat.Provider = SqlAssistant.Provider("Groq");
        chat.Draft = "Ciao";
        Assert.True(chat.NeedsKey);
        Assert.Contains("Groq", chat.ConfigurationHint);
        Assert.False(chat.SendCommand.CanExecute(null));
        Assert.False(chat.LoadModelsCommand.CanExecute(null));
        Assert.True(chat.ConfigureCommand.CanExecute(null));
        Assert.Empty(chat.Messages);
    }

    [Fact]
    public async Task CambiareFornitoreDuranteIlCaricamentoAnnullaIlVecchioEIgnoraIRisultatiTardivi()
    {
        var client = new PendingModelsClient();
        using var chat = new AssistantChatViewModel(client, settings: new AppSettings
        {
            AssistantProvider = "Ollama (locale)",
            AssistantKeys = new() { ["Groq"] = "chiave-fittizia", ["OpenAI"] = "chiave-fittizia" }
        }, save: () => { });
        chat.Provider = SqlAssistant.Provider("Groq");
        var old = await client.NextAsync();
        var oldTask = chat.LoadModelsCommand.ExecutionTask!;
        Assert.True(chat.IsLoadingModels);
        Assert.True(chat.CanChooseModel);
        Assert.True(chat.ConfigureCommand.CanExecute(null));
        chat.Draft = "Ciao";
        chat.Provider = SqlAssistant.Provider("OpenAI");
        var current = await client.NextAsync();
        Assert.True(old.Token.IsCancellationRequested);
        current.Response.SetResult(["modello-nuovo"]);
        await chat.LoadModelsCommand.ExecutionTask!;
        old.Response.SetResult(["modello-vecchio"]);
        await oldTask;
        Assert.Equal("OpenAI", chat.Provider.Name);
        Assert.Contains("modello-nuovo", chat.Models);
        Assert.DoesNotContain("modello-vecchio", chat.Models);
        Assert.Equal("Ciao", chat.Draft);
        Assert.False(chat.IsLoadingModels);
        chat.Model = "modello-nuovo";
        Assert.True(chat.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task UnFornitoreCheNonRispondeNonBloccaIControlliDellaChat()
    {
        var client = new PendingModelsClient();
        using var chat = new AssistantChatViewModel(client, settings: new AppSettings
        { AssistantProvider = "Ollama (locale)" }, save: () => { }, modelLoadTimeout: TimeSpan.FromSeconds(1));
        var loading = chat.LoadModelsCommand.ExecuteAsync(null);
        var request = await client.NextAsync();
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(chat.IsLoadingModels);
        Assert.True(chat.CanChooseModel);
        Assert.True(chat.LoadModelsCommand.CanExecute(null));
        Assert.Contains("non risponde", chat.Status);
        Assert.True(request.Token.IsCancellationRequested);
        request.Response.SetResult(["arrivato-tardi"]);
        Assert.Empty(chat.Models);
    }

    [Fact]
    public async Task RiaprireLaChatDuranteIlCaricamentoConservaTestoEFornitoreEConsenteAnnullamento()
    {
        var client = new PendingModelsClient();
        using var chat = new AssistantChatViewModel(client, settings: new AppSettings
        { AssistantProvider = "Ollama (locale)" }, save: () => { });
        chat.Draft = "Ciao";
        chat.RefreshConfiguration();
        var request = await client.NextAsync();
        var loading = chat.LoadModelsCommand.ExecutionTask!;
        chat.RefreshConfiguration();
        Assert.Equal("Ciao", chat.Draft);
        Assert.True(chat.IsLoadingModels);
        Assert.True(chat.CanChooseModel);
        chat.CancelModelsCommand.Execute(null);
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(chat.IsLoadingModels);
        request.Response.SetResult([]);
    }

    private sealed class PendingModelsClient : IAssistantChatClient
    {
        private readonly Channel<PendingModels> _requests = Channel.CreateUnbounded<PendingModels>();
        public Task<PendingModels> NextAsync() => _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public Task<IReadOnlyList<string>> ListModelsAsync(AssistantProvider provider, CancellationToken cancellationToken)
        {
            var request = new PendingModels(cancellationToken);
            _requests.Writer.TryWrite(request);
            // Ignora intenzionalmente l'annullamento per simulare anche client non cooperativi.
            return request.Response.Task;
        }
        public Task<string> SendAsync(AssistantProvider provider, string model, IReadOnlyList<AssistantChatMessage> messages,
            string? context, Action<string> onText, CancellationToken cancellationToken) => Task.FromResult("Risposta fittizia");
    }

    private sealed record PendingModels(CancellationToken Token)
    {
        public TaskCompletionSource<IReadOnlyList<string>> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
