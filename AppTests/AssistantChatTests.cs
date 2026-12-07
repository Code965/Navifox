using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Navifox.App.Services;
using Navifox.App.ViewModels;
using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    private static AssistantChatViewModel Chat(FakeChatClient client, Func<CancellationToken, Task<string?>>? context = null, AppSettings? settings = null) =>
        new(client, context, dispatch: action => action(), settings: settings ?? new AppSettings
        { AssistantProvider = "Ollama (locale)", AssistantModels = new() { ["Ollama (locale)"] = "modello-test" } }, save: () => { });

    [Fact]
    public async Task ISecondiMessaggiIncludonoDomandaERispostaPrecedentiMaNonInvianoContestoAutomaticamente()
    {
        var client = new FakeChatClient();
        var contextCalls = 0;
        using var chat = Chat(client, _ => { contextCalls++; return Task.FromResult<string?>("schema di prova"); });
        chat.Draft = "Prima domanda";
        await chat.SendCommand.ExecuteAsync(null);
        chat.Draft = "E poi?";
        await chat.SendCommand.ExecuteAsync(null);
        Assert.Equal(0, contextCalls);
        Assert.Null(client.Calls[0].Context);
        Assert.Equal(["user", "assistant", "user"], client.Calls[1].Messages.Select(m => m.Role));
        Assert.Equal("Risposta", client.Calls[1].Messages[1].Content);
        Assert.Equal(4, chat.Messages.Count);
        chat.NewChatCommand.Execute(null);
        chat.IncludeContext = true;
        chat.Draft = "Nuovo argomento";
        await chat.SendCommand.ExecuteAsync(null);
        Assert.Equal(1, contextCalls);
        Assert.Single(client.Calls[2].Messages);
        Assert.Equal("schema di prova", client.Calls[2].Context);
    }

    [Fact]
    public async Task InterrompereRipristinaIlTestoEIlTurnoParzialeNonEntraNellaCronologia()
    {
        var client = new FakeChatClient { WaitForCancellation = true };
        using var chat = Chat(client);
        chat.Draft = "Domanda interrotta";
        var sending = chat.SendCommand.ExecuteAsync(null);
        await client.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(chat.IsBusy);
        Assert.False(chat.SendCommand.CanExecute(null));
        Assert.False(chat.NewChatCommand.CanExecute(null));
        chat.StopCommand.Execute(null);
        await sending;
        Assert.False(chat.IsBusy);
        Assert.Equal("Risposta interrotta", chat.Messages[1].Status);
        Assert.Equal("Domanda interrotta", chat.Draft);
        client.WaitForCancellation = false;
        await chat.SendCommand.ExecuteAsync(null);
        Assert.Single(client.Calls[1].Messages);
    }

    [Fact]
    public async Task InterrompereNonSovrascriveLaProssimaDomandaGiaScritta()
    {
        var client = new FakeChatClient { WaitForCancellation = true };
        using var chat = Chat(client);
        chat.Draft = "Prima domanda";
        var sending = chat.SendCommand.ExecuteAsync(null);
        await client.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        chat.Draft = "Prossima domanda";
        chat.StopCommand.Execute(null);
        await sending;
        Assert.Equal("Prossima domanda", chat.Draft);
    }

    [Fact]
    public async Task ErroreDiReteRestaNellaChatERendePossibileRiprovare()
    {
        var client = new FakeChatClient { Error = new SqlAssistantException("Servizio non disponibile") };
        using var chat = Chat(client);
        chat.Draft = "Aiutami";
        await chat.SendCommand.ExecuteAsync(null);
        Assert.False(chat.IsBusy);
        Assert.True(chat.Messages[1].IsError);
        Assert.Contains("non disponibile", chat.Messages[1].Status);
        Assert.Equal("Aiutami", chat.Draft);
        client.Error = null;
        await chat.SendCommand.ExecuteAsync(null);
        Assert.Single(client.Calls[1].Messages);
    }

    [Fact]
    public async Task CambiareFornitoreConservaModelliEChiaviECaricaLaListaScelta()
    {
        var settings = new AppSettings { AssistantProvider = "OpenAI",
            AssistantKeys = new() { ["OpenAI"] = "cifrato-esistente" },
            AssistantModels = new() { ["OpenAI"] = "modello-cloud", ["Ollama (locale)"] = "modello-locale" } };
        using var chat = Chat(new FakeChatClient(), settings: settings);
        chat.Provider = SqlAssistant.Provider("Ollama (locale)");
        Assert.Equal("modello-locale", chat.Model);
        if (chat.LoadModelsCommand.ExecutionTask is { } automatic) await automatic;
        await chat.LoadModelsCommand.ExecuteAsync(null);
        Assert.Contains("modello-disponibile", chat.Models);
        chat.RefreshConfiguration();
        Assert.Contains("modello-disponibile", chat.Models);
        chat.Provider = SqlAssistant.Provider("OpenAI");
        Assert.Equal("modello-cloud", chat.Model);
        Assert.Equal("cifrato-esistente", settings.AssistantKeys["OpenAI"]);
        chat.Model = "";
        chat.Draft = "Ciao";
        Assert.False(chat.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task LaRichiestaCompatibileOpenAiInviaRuoliModelloEContestoEAccettaChunkDiUsoVuoti()
    {
        using var handler = new CaptureHandler("data: {\"choices\":[{\"delta\":{\"content\":\"Ciao\"}}]}\n\ndata: {\"choices\":[]}\n\ndata: [DONE]\n\n");
        using var http = new HttpClient(handler);
        var result = await new AssistantChatClient(http).SendAsync(SqlAssistant.Provider("Ollama (locale)"), "scelto",
            [new("user", "Prima"), new("assistant", "Risposta"), new("user", "Dopo")], "Schema: main", _ => { }, CancellationToken.None);
        Assert.Equal("Ciao", result);
        var json = JsonNode.Parse(handler.Body!)!;
        Assert.Equal("scelto", json["model"]!.GetValue<string>());
        Assert.Equal(4, json["messages"]!.AsArray().Count);
        Assert.Equal("assistant", json["messages"]![2]!["role"]!.GetValue<string>());
        Assert.Contains("Schema: main", json["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnthropicRiceveLaConversazioneConIPropriRuoliNativi()
    {
        var previous = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "test-non-valida");
            using var handler = new CaptureHandler("event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Ciao\"}}\n\nevent: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\",\"stop_sequence\":null},\"usage\":{\"output_tokens\":1}}\n\n");
            using var http = new HttpClient(handler);
            var client = new AssistantChatClient(http);
            var result = await client.SendAsync(SqlAssistant.Provider(SqlAssistant.AnthropicName), "modello-test",
                [new("user", "Prima"), new("assistant", "Risposta"), new("user", "Dopo")], null, _ => { }, CancellationToken.None);
            Assert.Equal("Ciao", result);
            var json = JsonNode.Parse(handler.Body!)!;
            Assert.Equal(3, json["messages"]!.AsArray().Count);
            Assert.Equal("assistant", json["messages"]![1]!["role"]!.GetValue<string>());
            Assert.Equal("modello-test", json["model"]!.GetValue<string>());
        }
        finally { Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previous); }
    }

    private sealed class CaptureHandler(string response) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "text/event-stream") };
        }
    }
}

public sealed class FakeChatClient : IAssistantChatClient
{
    public TaskCompletionSource SendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<(AssistantProvider Provider, string Model, IReadOnlyList<AssistantChatMessage> Messages, string? Context)> Calls { get; } = [];
    public bool WaitForCancellation { get; set; }
    public Exception? Error { get; set; }
    public async Task<string> SendAsync(AssistantProvider provider, string model, IReadOnlyList<AssistantChatMessage> messages,
        string? context, Action<string> onText, CancellationToken cancellationToken)
    {
        Calls.Add((provider, model, messages, context));
        SendStarted.TrySetResult();
        if (Error is not null) throw Error;
        onText("Ris");
        if (WaitForCancellation) await Task.Delay(Timeout.Infinite, cancellationToken);
        return "Risposta";
    }
    public Task<IReadOnlyList<string>> ListModelsAsync(AssistantProvider provider, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(["modello-disponibile"]);
}
