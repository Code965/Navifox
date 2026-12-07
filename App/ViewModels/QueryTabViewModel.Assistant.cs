using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Services;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>Scheda «Assistente» dell'editor: Claude spiega, genera, ottimizza e corregge le query.</summary>
public partial class QueryTabViewModel
{
    public const int AssistantTabIndex = 3;

    [ObservableProperty] private string _assistantText = string.Empty;
    [ObservableProperty] private string _assistantTitle = "Assistente SQL";
    [ObservableProperty] private bool _assistantBusy;
    [ObservableProperty] private string? _assistantSql;

    private string? _lastErrorSql;
    private string? _lastError;
    private CancellationTokenSource? _assistantRun;

    public bool AssistantConfigured => SqlAssistant.IsConfigured;
    public bool HasAssistantSql => !string.IsNullOrWhiteSpace(AssistantSql);
    partial void OnAssistantSqlChanged(string? value) => OnPropertyChanged(nameof(HasAssistantSql));

    private void RememberError(string sql, string error)
    {
        _lastErrorSql = sql;
        _lastError = error;
        OnPropertyChanged(nameof(HasLastError));
        OnPropertyChanged(nameof(LastErrorText));
    }

    /// <summary>C'è un errore recente: nei Messaggi compare «Proponi correzione».</summary>
    public bool HasLastError => _lastError is not null;
    public string LastErrorText => _lastError is null ? string.Empty : $"Errore: {_lastError}";

    private bool IsMySql => _profile.Kind == DatabaseKind.MySql;

    private string? TargetSql() =>
        !string.IsNullOrWhiteSpace(SelectedSql) ? SelectedSql
        : !string.IsNullOrWhiteSpace(CurrentStatementSql) ? CurrentStatementSql
        : string.IsNullOrWhiteSpace(SqlText) ? null : SqlText;

    private async Task<string> SchemaTextAsync()
    {
        if (Schema is null && SelectedDatabase is not null) await LoadSchemaAsync();
        return SqlAssistant.DescribeSchema(Schema);
    }

    private async Task RunAssistantAsync(string title, Func<Task<string?>> buildPrompt)
    {
        if (AssistantBusy) return;
        ResultTabIndex = AssistantTabIndex;
        AssistantTitle = title;
        AssistantSql = null;
        if (!SqlAssistant.IsConfigured)
        {
            AssistantText = $"L'assistente non è ancora configurato: {SqlAssistant.MissingConfiguration(SqlAssistant.Current)}.\n\n"
                + "Apri Strumenti › Opzioni › Assistente SQL e scegli il fornitore: Claude (Anthropic), OpenAI, Google Gemini, Mistral, Groq, OpenRouter, DeepSeek, xAI, "
                + "un servizio compatibile OpenAI oppure un modello in locale con Ollama o LM Studio (nessuna chiave, i dati restano sul computer).\n\n"
                + "Le richieste includono la query e la struttura del database (nomi di tabelle e colonne), mai i dati delle righe.";
            return;
        }
        AssistantBusy = true;
        AssistantText = $"Sto pensando… ({SqlAssistant.Description})";
        _assistantRun = new CancellationTokenSource();
        try
        {
            var prompt = await buildPrompt();
            // Senza richiesta resta l'eventuale spiegazione scritta da buildPrompt (es. «esegui prima la query»).
            if (prompt is null) { if (AssistantText.StartsWith("Sto pensando", StringComparison.Ordinal)) AssistantText = string.Empty; return; }
            var answer = await SqlAssistant.AskAsync(prompt, _profile.Kind, null,
                partial => Avalonia.Threading.Dispatcher.UIThread.Post(() => AssistantText = partial), _assistantRun.Token);
            AssistantText = answer;
            AssistantSql = SqlAssistant.ExtractSql(answer);
        }
        catch (OperationCanceledException) { AssistantText += "\n\n(richiesta interrotta)"; }
        catch (SqlAssistantException exception) { AssistantText = exception.Message; }
        catch (Exception exception) { AssistantText = $"Errore: {exception.Message}"; }
        finally
        {
            AssistantBusy = false;
            _assistantRun.Dispose();
            _assistantRun = null;
        }
    }

    [RelayCommand]
    private Task AssistExplainAsync() => RunAssistantAsync("Spiegazione della query", async () =>
    {
        var sql = TargetSql();
        if (sql is null) { StatusMessage = "Scrivi o seleziona una query da spiegare."; return null; }
        return SqlAssistant.ExplainPrompt(sql, await SchemaTextAsync());
    });

    [RelayCommand]
    private Task AssistGenerateAsync() => RunAssistantAsync("SQL generato", async () =>
    {
        if (_dialogs is null) return null;
        var request = await _dialogs.PromptAsync("Genera SQL", "Descrivi in italiano cosa vuoi ottenere (es. «i 10 clienti con più ordini nel 2025»):", string.Empty, "Genera");
        if (string.IsNullOrWhiteSpace(request)) return null;
        AssistantTitle = $"SQL generato · {request}";
        return SqlAssistant.GeneratePrompt(request, await SchemaTextAsync());
    });

    [RelayCommand]
    private Task AssistOptimizeAsync() => RunAssistantAsync("Ottimizzazione e indici", async () =>
    {
        var sql = TargetSql();
        if (sql is null) { StatusMessage = "Scrivi o seleziona una query da ottimizzare."; return null; }
        var statement = Navifox.Core.SqlScriptSplitter.Split(sql, _profile.Kind).FirstOrDefault() ?? sql;
        string? plan = null;
        if (statement.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || statement.TrimStart().StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var results = await _databaseAccess.ExecuteBatchAsync(_profile, SelectedDatabase, "EXPLAIN " + statement, 200, CancellationToken.None);
                if (results.FirstOrDefault()?.Result is { } explain)
                    plan = string.Join("\n", new[] { string.Join(" | ", explain.Columns.Select(c => c.Name)) }
                        .Concat(explain.Rows.Select(r => string.Join(" | ", r.Select(v => v?.ToString() ?? "NULL")))));
            }
            catch { /* senza piano si analizza solo il testo */ }
        }
        return SqlAssistant.OptimizePrompt(statement, plan, await SchemaTextAsync());
    });

    [RelayCommand]
    private Task AssistFixAsync() => RunAssistantAsync("Correzione dell'errore", async () =>
    {
        if (_lastError is null || _lastErrorSql is null) { AssistantText = "Nessun errore recente da correggere: esegui prima la query."; return null; }
        return SqlAssistant.FixPrompt(_lastErrorSql, _lastError, await SchemaTextAsync());
    });

    /// <summary>Converte la query (o la selezione) nel dialetto indicato: «MySql», «PostgreSql», «SqlServer», «Sqlite».</summary>
    [RelayCommand]
    private Task AssistConvertAsync(string? target)
    {
        if (!Enum.TryParse<DatabaseKind>(target, out var kind)) return Task.CompletedTask;
        return RunAssistantAsync($"Conversione in {SqlAssistant.DialectName(kind)}", () =>
        {
            var sql = TargetSql();
            if (sql is null) { StatusMessage = "Scrivi o seleziona l'SQL da convertire."; return Task.FromResult<string?>(null); }
            if (kind == _profile.Kind) { AssistantText = $"La query è già in {SqlAssistant.DialectName(kind)}: scegli un altro dialetto."; return Task.FromResult<string?>(null); }
            return Task.FromResult<string?>(AiAssist.ConvertPrompt(sql, _profile.Kind, kind));
        });
    }

    /// <summary>Testo dell'ultima istruzione di cui si è mostrato il piano (per la spiegazione con l'IA).</summary>
    private string? _lastPlanSql;

    public bool HasPlan => PlanNodes.Count > 0;

    [RelayCommand]
    private Task AssistPlanAsync() => RunAssistantAsync("Lettura del piano di esecuzione", async () =>
    {
        if (PlanNodes.FirstOrDefault() is not { } root || _lastPlanSql is null)
        {
            AssistantText = "Premi prima «Explain» per ottenere il piano di esecuzione della query.";
            return null;
        }
        return AiAssist.PlanPrompt(_lastPlanSql, AiAssist.DescribePlan(root), await SchemaTextAsync());
    });

    // ───────────── Dal testo alla query, nell'editor (Ctrl+I) ─────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInlineSql))]
    private string? _inlineSql;
    [ObservableProperty] private string _inlineStatus = string.Empty;
    [ObservableProperty] private bool _isInlineOpen;
    [ObservableProperty] private bool _inlineBusy;
    public bool HasInlineSql => !string.IsNullOrWhiteSpace(InlineSql);
    private CancellationTokenSource? _inlineRun;

    /// <summary>L'utente ha accettato la proposta: la vista la inserisce sotto il commento.</summary>
    public event Action<string>? InlineAccepted;

    /// <summary>Genera l'SQL per la richiesta scritta nel commento (o selezionata) e lo propone sopra l'editor, senza toccare il testo.</summary>
    public async Task GenerateInlineAsync(string request)
    {
        request = request.Trim().TrimStart('-').Trim();
        if (request.Length == 0) { StatusMessage = "Scrivi la richiesta in un commento (-- …) e premi Ctrl+I."; return; }
        _inlineRun?.Cancel();
        var run = _inlineRun = new CancellationTokenSource();
        IsInlineOpen = true;
        InlineSql = null;
        if (!SqlAssistant.IsConfigured)
        {
            InlineStatus = $"Assistente non configurato: {SqlAssistant.MissingConfiguration(SqlAssistant.Current)}. Scegli fornitore e modello in Opzioni › Assistente SQL o nella chat AI.";
            return;
        }
        InlineBusy = true;
        InlineStatus = $"Scrivo la query per «{request}»… ({SqlAssistant.Description})";
        try
        {
            var prompt = AiAssist.InlineSqlPrompt(request, await SchemaTextAsync(), SqlText);
            var answer = await Task.Run(() => SqlAssistant.AskAsync(prompt, _profile.Kind, null,
                partial => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_inlineRun == run) InlineSql = SqlAssistant.ExtractSql(partial) ?? partial; }), run.Token), run.Token);
            if (_inlineRun != run) return;
            InlineSql = SqlAssistant.ExtractSql(answer) ?? answer.Trim();
            InlineStatus = $"Proposta per «{request}». Tab o «Inserisci» per aggiungerla sotto il commento, Esc per scartarla.";
        }
        catch (OperationCanceledException) { if (_inlineRun == run) { InlineStatus = "Richiesta interrotta."; InlineSql = null; } }
        catch (Exception exception) { if (_inlineRun == run) { InlineStatus = exception.Message; InlineSql = null; } }
        finally { if (_inlineRun == run) InlineBusy = false; }
    }

    [RelayCommand]
    private void AcceptInline()
    {
        if (!HasInlineSql || InlineBusy) return;
        var sql = InlineSql!;
        CloseInline();
        InlineAccepted?.Invoke(sql);
    }

    [RelayCommand]
    private void DiscardInline() => CloseInline();

    private void CloseInline()
    {
        _inlineRun?.Cancel();
        _inlineRun = null;
        InlineBusy = false;
        IsInlineOpen = false;
        InlineSql = null;
        InlineStatus = string.Empty;
    }

    [RelayCommand]
    private void StopAssistant() => _assistantRun?.Cancel();

    [RelayCommand]
    private void InsertAssistantSql()
    {
        if (string.IsNullOrWhiteSpace(AssistantSql)) return;
        if (string.IsNullOrWhiteSpace(SqlText)) SqlText = AssistantSql;
        else InsertRequested?.Invoke(Environment.NewLine + AssistantSql + Environment.NewLine);
    }

    [RelayCommand]
    private void ReplaceWithAssistantSql()
    {
        if (!string.IsNullOrWhiteSpace(AssistantSql)) SqlText = AssistantSql;
    }

    [RelayCommand]
    private async Task CopyAssistantAsync()
    {
        if (string.IsNullOrEmpty(AssistantText)) return;
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow.Clipboard: { } clipboard })
            await clipboard.SetTextAsync(AssistantText);
        StatusMessage = "Risposta dell'assistente copiata.";
    }
}
