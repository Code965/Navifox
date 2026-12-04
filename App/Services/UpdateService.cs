using System.Reflection;
using Velopack;
using Velopack.Sources;
using System.Net.Http.Headers;

namespace Navifox.App.Services;

/// <summary>
/// Aggiornamenti automatici tramite Velopack. La sorgente (cartella, condivisione di rete, URL web o repository GitHub)
/// si imposta in Strumenti › Opzioni; se vuota si usa quella incorporata in fase di release.
/// </summary>
public sealed class UpdateService
{
    private UpdateInfo? _pending;
    private LinuxPackageUpdate? _linuxPackage;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Sorgente predefinita incorporata dallo script di release (proprietà MSBuild NavifoxUpdateSource).</summary>
    public static string DefaultSource { get; } =
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "NavifoxUpdateSource")?.Value ?? string.Empty;

    public static string EffectiveSource => string.IsNullOrWhiteSpace(AppSettings.Current.UpdateSource) ? DefaultSource : AppSettings.Current.UpdateSource.Trim();

    public static string CurrentVersion
    {
        get
        {
            var info = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return info?.Split('+')[0] ?? "0.0.0";
        }
    }

    /// <summary>True se Navifox è stato installato con il setup (e non avviato dalla cartella di compilazione).</summary>
    public bool IsInstalled => CreateManager() is { IsInstalled: true };
    public bool CanCheckUpdates => IsInstalled || OperatingSystem.IsLinux() && GithubApiUrl() is not null;
    public bool RequiresPackageInstall => _linuxPackage is not null;

    public string? PendingVersion => _linuxPackage?.Version ?? _pending?.TargetFullRelease.Version.ToString();
    /// <summary>Note di rilascio della versione scaricata (Markdown), da mostrare nella finestra dell'aggiornamento.</summary>
    public string? PendingNotes => _linuxPackage?.Notes ?? _pending?.TargetFullRelease.NotesMarkdown;

    private static Uri? GithubApiUrl()
    {
        if (!Uri.TryCreate(EffectiveSource, UriKind.Absolute, out var source) || source.Scheme != "https" || source.Host != "github.com") return null;
        var parts = source.AbsolutePath.Trim('/').Split('/');
        return parts.Length == 2 ? new Uri($"https://api.github.com/repos/{parts[0]}/{parts[1].Replace(".git", "")}/releases/latest") : null;
    }

    private static UpdateManager? CreateManager()
    {
        var source = EffectiveSource;
        if (string.IsNullOrWhiteSpace(source)) return null;
        try
        {
            IUpdateSource updateSource;
            if (source.Contains("github.com", StringComparison.OrdinalIgnoreCase))
                updateSource = new GithubSource(source, Environment.GetEnvironmentVariable("NAVIFOX_GITHUB_TOKEN"), prerelease: false);
            else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                updateSource = new SimpleWebSource(source);
            else
                updateSource = new SimpleFileSource(new DirectoryInfo(source)); // cartella locale o \\server\condivisione
            return new UpdateManager(updateSource);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Cerca una nuova versione e, se c'è, la scarica. Restituisce la versione pronta da installare.</summary>
    public async Task<string?> CheckAndDownloadAsync(Action<int>? progress = null)
    {
        var manager = CreateManager();
        if (manager is not { IsInstalled: true })
        {
            if (!OperatingSystem.IsLinux() || GithubApiUrl() is not { } api) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.UserAgent.ParseAdd("NaviFox/" + CurrentVersion);
            if (Environment.GetEnvironmentVariable("NAVIFOX_GITHUB_TOKEN") is { Length: > 0 } token)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            _linuxPackage = LinuxPackageUpdate.Parse(await response.Content.ReadAsStringAsync(), CurrentVersion);
            return PendingVersion;
        }
        var update = await manager.CheckForUpdatesAsync();
        if (update is null) return null;
        await manager.DownloadUpdatesAsync(update, progress);
        _pending = update;
        return PendingVersion;
    }

    /// <summary>Chiude Navifox, applica l'aggiornamento scaricato e riavvia.</summary>
    public void ApplyAndRestart()
    {
        if (_linuxPackage is { } package) { DesktopIntegration.OpenUrl(package.Download.AbsoluteUri); return; }
        if (_pending is null || CreateManager() is not { } manager) return;
        manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }
}
