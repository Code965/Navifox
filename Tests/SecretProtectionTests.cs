using System.Security.Cryptography;
using System.Text;
using Navifox.Core;
using Xunit;

namespace Navifox.Tests;

public sealed class SecretProtectionTests
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("MosaicDB/profile-secret/v1");

    [Fact]
    public void LaCifraturaLinuxConservaUnicodeSenzaScrivereIlSegretoNelTestoSalvato()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var protector = new AesSecretProtector(_ => key);
        var first = protector.Protect("password àè🔑", Purpose);
        var second = protector.Protect("password àè🔑", Purpose);
        Assert.NotEqual(first, second);
        Assert.DoesNotContain("password", first);
        Assert.Equal("password àè🔑", protector.Unprotect(first, Purpose));
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(first, Encoding.UTF8.GetBytes("chiave-assistente")));
        var changed = Convert.FromBase64String(first.Split(':')[1]);
        changed[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(first.Split(':')[0] + ":" + Convert.ToBase64String(changed), Purpose));
    }

    [Fact]
    public void UnSegretoVuotoNonRichiedeIlPortachiavi()
    {
        var protector = new AesSecretProtector(_ => throw new InvalidOperationException("Portachiavi non richiesto"));
        Assert.Equal("", protector.Protect("", Purpose));
        Assert.Equal("", protector.Unprotect("", Purpose));
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(Convert.ToBase64String([1, 2, 3]), Purpose));
    }

    [Fact]
    public void LaLetturaNonRichiedeLaCreazioneDiUnaNuovaChiave()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var creating = new AesSecretProtector(create => { Assert.True(create); return key; });
        var reading = new AesSecretProtector(create => { Assert.False(create); return key; });
        Assert.Equal("segreto", reading.Unprotect(creating.Protect("segreto", Purpose), Purpose));
    }

    [Fact]
    public void LeCredenzialiWindowsEsistentiRestanoCompatibili()
    {
        if (!OperatingSystem.IsWindows()) return;
        var original = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes("legacy-password"), Purpose, DataProtectionScope.CurrentUser));
        Assert.Equal("legacy-password", SecretProtection.Current.Unprotect(original, Purpose));
        var updated = SecretProtection.Current.Protect("nuova-password", Purpose);
        Assert.Equal("nuova-password", Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(updated), Purpose, DataProtectionScope.CurrentUser)));
    }

    [Fact]
    public void PortachiaviLinuxPersistenteTraIstanze()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("NAVIFOX_KEYRING_IT") != "1") return;
        var encrypted = SecretProtection.CreateLinuxProtector().Protect("native-keyring-test", Purpose);
        Assert.Equal("native-keyring-test", SecretProtection.CreateLinuxProtector().Unprotect(encrypted, Purpose));
    }
}
