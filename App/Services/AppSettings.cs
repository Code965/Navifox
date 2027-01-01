using System.Text.Json;

namespace Navifox.App.Services;

/// <summary>Preferenze dell'applicazione (Strumenti › Opzioni), salvate in %APPDATA%\Navifox\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string FilePath = Navifox.Core.AppPaths.File("settings.json");

    public static AppSettings Current { get; private set; } = new();

    /// <summary>"Sistema", "Chiaro" o "Scuro".</summary>
    public string Theme { get; set; } = "Sistema";
    public bool LimitRecords { get; set; } = true;
    public int PageSize { get; set; } = 1000;
    public string MonitorInterval { get; set; } = "5 s";
    public bool RecordHistory { get; set; } = true;
    public int QueryMaxRows { get; set; } = 1000;
    public bool ShowTreeOnStartup { get; set; } = true;
    public bool ShowInfoOnStartup { get; set; } = true;
    public double TreePanelWidth { get; set; } = 280;
    public double InfoPanelWidth { get; set; } = 300;
    public bool ShowChatOnStartup { get; set; }
    public double ChatPanelWidth { get; set; } = 420;
    /// <summary>Controlla gli aggiornamenti all'avvio.</summary>
    public bool CheckUpdatesOnStartup { get; set; } = true;
    /// <summary>Versione per cui l'utente ha scelto «Salta questa versione»: all'avvio non si mostra la finestra.</summary>
    public string? SkippedUpdateVersion { get; set; }
    /// <summary>Modalità sicura: conferma prima di UPDATE/DELETE senza WHERE, DROP e TRUNCATE.</summary>
    public bool SafeMode { get; set; } = true;
    /// <summary>«Quante righe toccherai?» per UPDATE/DELETE dall'editor: "Sempre", "Conferme" (solo quando c'è già una conferma) o "Mai".</summary>
    public string RowPreview { get; set; } = "Conferme";
    /// <summary>Riga del filtro rapido sotto le intestazioni delle griglie.</summary>
    public bool QuickFilterRow { get; set; } = true;
    /// <summary>Formattazione condizionale delle griglie: numeri negativi in rosso, scadenze passate evidenziate.</summary>
    public bool ConditionalFormatting { get; set; } = true;
    /// <summary>Dopo un errore imprevisto propone di inviare una segnalazione anonima (si apre GitHub, nulla parte da solo).</summary>
    public bool OfferCrashReports { get; set; } = true;
    /// <summary>Lingua dell'interfaccia: "" = automatica (quella di Windows), "it" o "en". Vale dal riavvio.</summary>
    public string Language { get; set; } = string.Empty;
    /// <summary>Fuso orario delle sessioni: true = ora del PC (predefinito), false = ora del server.</summary>
    public bool UseLocalTimeZone { get; set; } = true;
    /// <summary>Server Monitor: avviso se le connessioni superano questa percentuale del massimo (0 = disattivato).</summary>
    public int MonitorAlertConnectionsPercent { get; set; } = 80;
    /// <summary>Server Monitor: avviso per le query in esecuzione da più di questi secondi (0 = disattivato).</summary>
    public int MonitorAlertSlowSeconds { get; set; } = 30;
    /// <summary>Editor di campo della griglia: "right" (a destra) o "bottom" (in basso), con le dimensioni scelte.</summary>
    public string FieldPanelPosition { get; set; } = "right";
    public double FieldPanelWidth { get; set; } = 340;
    public double FieldPanelHeight { get; set; } = 220;
    /// <summary>Chiave API Anthropic protetta con il sistema di credenziali della piattaforma.</summary>
    public string? AnthropicApiKeyProtected { get; set; }
    /// <summary>Fornitore dell'assistente SQL (vedi SqlAssistant.Providers).</summary>
    public string AssistantProvider { get; set; } = "Anthropic (Claude)";
    /// <summary>Chiavi API cifrate, modello e indirizzo per ciascun fornitore.</summary>
    public Dictionary<string, string> AssistantKeys { get; set; } = [];
    public Dictionary<string, string> AssistantModels { get; set; } = [];
    public Dictionary<string, string> AssistantBaseUrls { get; set; } = [];
    public Dictionary<string, string> AssistantCliPaths { get; set; } = [];
    /// <summary>Sorgente aggiornamenti; vuota = quella incorporata nella release.</summary>
    public string UpdateSource { get; set; } = string.Empty;
    /// <summary>File SQL aperti di recente (File › Apri recenti).</summary>
    public List<string> RecentFiles { get; set; } = [];
    /// <summary>Cartella dei file .sql di procedure e funzioni, per «idConnessione|database».</summary>
    public Dictionary<string, string> ScriptFolders { get; set; } = [];
    /// <summary>Tabelle aperte di recente («idConnessione|database|schema|tabella») per la pagina iniziale.</summary>
    public List<string> RecentTables { get; set; } = [];
    /// <summary>Connessioni aperte di recente (id).</summary>
    public List<string> RecentConnections { get; set; } = [];
    /// <summary>Preferiti: «table|id|database|schema|tabella» oppure «query|id».</summary>
    public List<string> Favorites { get; set; } = [];
    /// <summary>Gruppi di tabelle (Gestisci gruppo).</summary>
    public List<TableGroupEntry> TableGroups { get; set; } = [];
    /// <summary>Riapre all'avvio le schede dell'ultima sessione.</summary>
    public bool RestoreSession { get; set; } = true;
    public string? LastSession { get; set; }
    /// <summary>Cartelle di connessioni create dall'utente (anche vuote).</summary>
    public List<string> ConnectionFolders { get; set; } = [];
    /// <summary>Ordine scelto dall'utente per cartelle («f:percorso») e connessioni («c:id») nell'albero.</summary>
    public List<string> TreeOrder { get; set; } = [];
    /// <summary>Cartelle chiuse dall'utente (percorsi).</summary>
    public List<string> CollapsedFolders { get; set; } = [];
    /// <summary>Posizioni delle tabelle nei diagrammi ER, per «profilo|database|schema».</summary>
    public Dictionary<string, string> ModelLayouts { get; set; } = [];

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)) Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            Current = new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}


/// <summary>Tabella assegnata a un gruppo (Table null = gruppo vuoto). Key = «idConnessione|database|schema».</summary>
public sealed class TableGroupEntry
{
    public string Key { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string? Table { get; set; }
}
