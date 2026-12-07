using System.Text.Json;
using Navifox.App.Services;
using Navifox.App.ViewModels;
using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    [Fact]
    public void SvuotareIlPercorsoNelleOpzioniRipristinaLaRicercaAutomaticaDelCli()
    {
        var provider = SqlAssistant.Providers.Single(p => p.Cli == AssistantCliKind.Codex);
        var paths = AppSettings.Current.AssistantCliPaths;
        var previous = paths.GetValueOrDefault(provider.Name);
        var fakePath = Path.Combine(fixture.Root, "cli-salvato.exe");
        File.WriteAllText(fakePath, "segnaposto");
        try
        {
            paths[provider.Name] = fakePath;
            Assert.Equal(fakePath, AssistantCli.Find(provider));
            Assert.NotEqual(fakePath, AssistantCli.Find(provider, ""));
        }
        finally { if (previous is null) paths.Remove(provider.Name); else paths[provider.Name] = previous; }
    }

    [Theory]
    [InlineData(AssistantCliKind.Codex)]
    [InlineData(AssistantCliKind.Gemini)]
    [InlineData(AssistantCliKind.Claude)]
    public async Task ICLIRicevonoLaConversazioneSuStdinSenzaChiaviApiONomiDiFileSensibili(AssistantCliKind kind)
    {
        var executable = Path.Combine(fixture.Root, "cli-test.exe");
        await File.WriteAllTextAsync(executable, "segnaposto");
        var fake = new CliRunnerProbe();
        var provider = SqlAssistant.Providers.Single(p => p.Cli == kind);
        var client = new AssistantCli(fake, executable);
        var answer = await client.SendAsync(provider, "modello&letterale", [new("user", "prima domanda"), new("assistant", "prima risposta"), new("user", "select con 'apici' & simboli")],
            "schema condiviso", _ => { }, CancellationToken.None);
        Assert.Equal("Risposta", answer);
        Assert.NotNull(fake.Last);
        Assert.Contains("prima risposta", fake.Last.Input);
        Assert.Contains("schema condiviso", fake.Last.Input);
        Assert.DoesNotContain("prima domanda", string.Join(' ', fake.Last.Arguments));
        Assert.Contains("modello&letterale", fake.Last.Arguments);
        Assert.False(Directory.Exists(fake.Last.Directory));
        Assert.False(provider.NeedsKey);
        Assert.False(provider.IsLocal);
    }

    [Fact]
    public void LaConfigurazioneCliNascondeIParametriApiEConservaLeChiaviEsistenti()
    {
        var settings = AppSettings.Current;
        var previousProvider = settings.AssistantProvider;
        var keys = new Dictionary<string, string>(settings.AssistantKeys);
        try
        {
            var provider = SqlAssistant.Providers.Single(p => p.Cli == AssistantCliKind.Codex);
            SqlAssistant.Save(provider, null, "default", null);
            var options = new OptionsViewModel();
            Assert.True(options.AssistantShowsCli);
            Assert.False(options.AssistantShowsKey);
            Assert.False(options.AssistantShowsUrl);
            Assert.Contains("codex login", options.AssistantCliHint);
            Assert.Equal(keys, settings.AssistantKeys);
            using var chat = new AssistantChatViewModel(new FakeChatClient(), settings: new AppSettings { AssistantProvider = provider.Name }, save: () => { });
            chat.Draft = "Ciao";
            Assert.False(chat.NeedsKey);
            Assert.True(chat.SendCommand.CanExecute(null));
        }
        finally { settings.AssistantProvider = previousProvider; }
    }

    [Theory]
    [InlineData(AssistantCliKind.Codex, "{\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"Risposta\"}}")]
    [InlineData(AssistantCliKind.Gemini, "{\"type\":\"message\",\"role\":\"assistant\",\"content\":\"Risposta\",\"delta\":true}")]
    [InlineData(AssistantCliKind.Claude, "{\"type\":\"result\",\"is_error\":false,\"result\":\"Risposta\"}")]
    public void LoStreamingLeggeSoloIlTestoPubblicoDelCli(AssistantCliKind kind, string message)
    {
        var chunks = new List<string>();
        var parser = new CliResponseParser(kind, chunks.Add);
        parser.Read("riga diagnostica non JSON");
        parser.Read("\"una stringa JSON non è un evento\"");
        parser.Read("{\"type\":\"item.completed\",\"item\":{\"type\":\"reasoning\",\"text\":\"interno\"}}");
        parser.Read(message);
        Assert.Equal("Risposta", parser.Finish());
        Assert.DoesNotContain(chunks, chunk => chunk.Contains("interno"));
    }

    [Fact]
    public void ClaudeNonDuplicaLaRispostaCompletaDopoLePartiInStreaming()
    {
        var parser = new CliResponseParser(AssistantCliKind.Claude, _ => { });
        parser.Read("{\"type\":\"stream_event\",\"event\":{\"delta\":{\"type\":\"text_delta\",\"text\":\"Ris\"}}}");
        parser.Read("{\"type\":\"result\",\"is_error\":false,\"result\":\"Risposta\"}");
        Assert.Equal("Risposta", parser.Finish());
        parser.Read("{\"type\":\"result\",\"is_error\":true,\"result\":\"Limite di utilizzo raggiunto\"}");
        Assert.Contains("Limite", Assert.Throws<SqlAssistantException>(() => parser.Finish()).Message);
    }

    [Fact]
    public async Task InterrompereLaChatAnnullaIlProcessoCliERendePossibileRiprovare()
    {
        var executable = Path.Combine(fixture.Root, "cli-cancel-test.exe");
        await File.WriteAllTextAsync(executable, "segnaposto");
        var fake = new CliRunnerProbe { Wait = true };
        var provider = SqlAssistant.Providers.Single(p => p.Cli == AssistantCliKind.Codex);
        using var cts = new CancellationTokenSource();
        var sending = new AssistantCli(fake, executable).SendAsync(provider, "default", [new("user", "Ciao")], null, _ => { }, cts.Token);
        await fake.Started.Task;
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.False(Directory.Exists(fake.Last!.Directory));
    }

    [Fact]
    public void UnoShimNpmNonInvocaLaShellEConservaGliArgomentiLetterali()
    {
        var root = Path.Combine(fixture.Root, "npm-test");
        var js = Path.Combine(root, "node_modules", "@google", "gemini-cli", "dist", "index.js");
        Directory.CreateDirectory(Path.GetDirectoryName(js)!);
        File.WriteAllText(js, "segnaposto");
        var info = AssistantCliRunner.StartInfo(Path.Combine(root, "gemini.cmd"), ["--model", "x & echo non-eseguire"], root);
        Assert.Equal("node", info.FileName);
        Assert.Equal(js, info.ArgumentList[0]);
        Assert.Equal("x & echo non-eseguire", info.ArgumentList[2]);
        Assert.False(info.UseShellExecute);
        Assert.True(info.CreateNoWindow);
    }

    private sealed class CliRunnerProbe : IAssistantCliRunner
    {
        public CliInvocation? Last { get; private set; }
        public bool Wait { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task RunAsync(CliInvocation invocation, Action<string> onLine, CancellationToken token)
        {
            Last = invocation;
            Started.TrySetResult();
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            if (invocation.Arguments.Contains("exec")) onLine("{\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"Risposta\"}}");
            else if (invocation.Arguments.Contains("--tools")) onLine("{\"type\":\"result\",\"is_error\":false,\"result\":\"Risposta\"}");
            else onLine("{\"type\":\"message\",\"role\":\"assistant\",\"content\":\"Risposta\"}");
        }
        public Task<IReadOnlyList<string>> CodexModelsAsync(string executable, string directory, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>(["modello-test"]);
    }
}
