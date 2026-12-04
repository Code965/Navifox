using System.Security.Cryptography;
using System.Text;

namespace Navifox.Core;

public interface ISecretProtector
{
    string Protect(string value, byte[] purpose);
    string Unprotect(string value, byte[] purpose);
}

/// <summary>Windows conserva il formato DPAPI esistente; Linux custodisce la chiave nel portachiavi del desktop.</summary>
public static class SecretProtection
{
    private static readonly Lazy<ISecretProtector> Platform = new(() => OperatingSystem.IsWindows()
        ? new WindowsProtector() : OperatingSystem.IsLinux() ? CreateLinuxProtector()
        : throw new PlatformNotSupportedException("Protezione delle credenziali non disponibile su questo sistema."));

    public static ISecretProtector Current => Platform.Value;

    public static ISecretProtector CreateLinuxProtector() => new AesSecretProtector(new LinuxKeyringKey().Get);

    private sealed class WindowsProtector : ISecretProtector
    {
        public string Protect(string value, byte[] purpose)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), purpose, DataProtectionScope.CurrentUser));
        }

        public string Unprotect(string value, byte[] purpose)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), purpose, DataProtectionScope.CurrentUser));
        }
    }
}

/// <summary>Formato autenticato e separato per finalità; la chiave non viene scritta nei file dell'applicazione.</summary>
public sealed class AesSecretProtector(Func<bool, byte[]> keyProvider) : ISecretProtector
{
    private const string Prefix = "navifox-secret-v1:";
    private const int NonceLength = 12;
    private const int TagLength = 16;

    public string Protect(string value, byte[] purpose)
    {
        if (value.Length == 0) return string.Empty;
        var plain = Encoding.UTF8.GetBytes(value);
        try
        {
            var result = new byte[NonceLength + TagLength + plain.Length];
            RandomNumberGenerator.Fill(result.AsSpan(0, NonceLength));
            using var aes = new AesGcm(keyProvider(true), TagLength);
            aes.Encrypt(result.AsSpan(0, NonceLength), plain, result.AsSpan(NonceLength + TagLength), result.AsSpan(NonceLength, TagLength), purpose);
            return Prefix + Convert.ToBase64String(result);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public string Unprotect(string value, byte[] purpose)
    {
        if (value.Length == 0) return string.Empty;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException("Queste credenziali appartengono a un altro sistema. Reinserisci le password su Linux.");
        var encrypted = Convert.FromBase64String(value[Prefix.Length..]);
        if (encrypted.Length < NonceLength + TagLength) throw new CryptographicException("Credenziali cifrate non valide.");
        var plain = new byte[encrypted.Length - NonceLength - TagLength];
        try
        {
            using var aes = new AesGcm(keyProvider(false), TagLength);
            aes.Decrypt(encrypted.AsSpan(0, NonceLength), encrypted.AsSpan(NonceLength + TagLength), encrypted.AsSpan(NonceLength, TagLength), plain, purpose);
            return Encoding.UTF8.GetString(plain);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
