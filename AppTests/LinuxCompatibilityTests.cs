using System.Security.Cryptography;
using System.Text.Json;
using Navifox.App.Services;
using Navifox.Core;
using Navifox.Core.Models;
using Navifox.Dialects;
using Xunit;

namespace Navifox.AppTests;

public sealed partial class WorkflowTests
{
    [Fact]
    public async Task IProfiliSalvatiConLaProtezioneLinuxConservanoTuttiISegreti()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var file = Path.Combine(fixture.Root, Guid.NewGuid() + ".json");
        var store = new ConnectionProfileStore(file, new AesSecretProtector(_ => key));
        var profile = new ConnectionProfile { Name = "Linux", Password = "password-test", ConnectionStringOverride = "connection-test", SshPassword = "ssh-test", SshPrivateKeyPassphrase = "passphrase-test" };
        await store.SaveAsync([profile]);
        var json = await File.ReadAllTextAsync(file);
        Assert.DoesNotContain("password-test", json);
        Assert.DoesNotContain("connection-test", json);
        Assert.DoesNotContain("ssh-test", json);
        Assert.Equal(profile, Assert.Single(await new ConnectionProfileStore(file, new AesSecretProtector(_ => key)).LoadAsync()));
    }

    [Fact]
    public void UnAggiornamentoLinuxSelezionaSoloIlDebStabilePiuRecente()
    {
        string Release(string tag, bool prerelease, params (string Name, string Url)[] assets) => JsonSerializer.Serialize(new
        {
            draft = false, prerelease, tag_name = tag, body = "Novità", assets = assets.Select(a => new { name = a.Name, browser_download_url = a.Url })
        });
        var windows = ("Navifox-win-Setup.exe", "https://github.com/Code965/Navifox/releases/download/v1.10.0/setup.exe");
        var deb = ("Navifox-1.10.0-linux-x64.deb", "https://github.com/Code965/Navifox/releases/download/v1.10.0/Navifox-1.10.0-linux-x64.deb");
        Assert.Null(LinuxPackageUpdate.Parse(Release("v1.10.0", false, windows), "1.9.6"));
        Assert.Null(LinuxPackageUpdate.Parse(Release("v1.10.0", true, deb), "1.9.6"));
        Assert.Null(LinuxPackageUpdate.Parse(Release("v1.10.0", false, deb), "1.10.0"));
        Assert.Null(LinuxPackageUpdate.Parse(Release("v1.10.0", false, (deb.Item1, "http://example.test/unsafe.deb")), "1.9.6"));
        var update = LinuxPackageUpdate.Parse(Release("v1.10.0", false, windows, deb), "1.9.6");
        Assert.NotNull(update);
        Assert.Equal("1.10.0", update.Version);
        Assert.Equal(deb.Item2, update.Download.AbsoluteUri);
    }

    [Fact]
    public void IlCollegamentoLinuxProteggeGliArgomentiEIFieldCode()
    {
        var entry = DesktopIntegration.LinuxDesktopEntry("Titolo\nExec=non-eseguire", "/home/test/My Apps/Navifox", "table|id|db|schema|tabella%u\"$`", "/home/test/icon.png");
        Assert.Single(entry.Split('\n'), l => l.StartsWith("Exec="));
        Assert.Contains("tabella%%u", entry);
        Assert.Contains("Name=Titolo\\nExec=non-eseguire", entry);
        Assert.Contains("--open", entry);
    }
}
