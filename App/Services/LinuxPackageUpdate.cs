using System.Text.Json;

namespace Navifox.App.Services;

public sealed record LinuxPackageUpdate(string Version, string? Notes, Uri Download)
{
    public static LinuxPackageUpdate? Parse(string json, string currentVersion)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString()?.TrimStart('v');
        if (!System.Version.TryParse(tag, out var latest) || !System.Version.TryParse(currentVersion.Split('-')[0], out var current) || latest <= current) return null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString()?.EndsWith("-linux-x64.deb", StringComparison.Ordinal) != true) continue;
            if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var download)
                || download.Scheme != "https" || download.Host != "github.com") continue;
            return new(tag!, root.TryGetProperty("body", out var body) ? body.GetString() : null, download);
        }
        return null;
    }
}
