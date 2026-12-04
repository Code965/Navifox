using System.Diagnostics;
using System.Security.Cryptography;

namespace Navifox.Core;

/// <summary>Secret Service (GNOME Keyring/KWallet): secret-tool riceve la chiave solo tramite stdin, mai negli argomenti.</summary>
internal sealed class LinuxKeyringKey
{
    private byte[]? _cached;
    private readonly object _gate = new();
    private const string SecretTool = "/usr/bin/secret-tool";

    public byte[] Get(bool create)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        lock (_gate)
        {
            if (_cached is not null) return _cached;
            if (!File.Exists(SecretTool)) throw new InvalidOperationException("Il portachiavi Linux richiede libsecret-tools. Installa il pacchetto e riprova.");
            // Serializza la prima creazione anche tra più processi Navifox: nessuna chiave viene scritta in questo file.
            using var keyLock = LockCreation();
            var lookup = Run(["lookup", "application", "Navifox", "purpose", "local-secret-key-v1"]);
            if (lookup.ExitCode == 0 && !string.IsNullOrWhiteSpace(lookup.Output))
                return _cached = DecodeKey(lookup.Output.Trim());
            if (lookup.Error.Length > 0)
                throw new InvalidOperationException("Il portachiavi Linux non è disponibile o è bloccato. Sblocca il portachiavi della sessione e riprova.");
            if (!create)
                throw new CryptographicException("La chiave di Navifox non è disponibile nel portachiavi Linux. Sblocca il portachiavi originale per leggere le credenziali.");
            var generated = RandomNumberGenerator.GetBytes(32);
            try
            {
                var store = Run(["store", "--label=NaviFox: protezione credenziali", "application", "Navifox", "purpose", "local-secret-key-v1"], Convert.ToBase64String(generated));
                if (store.ExitCode != 0) throw new InvalidOperationException("Impossibile salvare la chiave nel portachiavi Linux. Sblocca il portachiavi della sessione e riprova.");
                // Rilegge il valore persistito prima di usarlo per cifrare dati dell'utente.
                var saved = Run(["lookup", "application", "Navifox", "purpose", "local-secret-key-v1"]);
                if (saved.ExitCode != 0 || !CryptographicOperations.FixedTimeEquals(generated, DecodeKey(saved.Output.Trim())))
                    throw new CryptographicException("Il portachiavi Linux non ha conservato la chiave di Navifox.");
                return _cached = generated;
            }
            catch { CryptographicOperations.ZeroMemory(generated); throw; }
        }
    }

    private static byte[] DecodeKey(string value)
    {
        var key = Convert.FromBase64String(value);
        if (key.Length != 32) throw new CryptographicException("La chiave di Navifox nel portachiavi non è valida.");
        return key;
    }

    private static FileStream LockCreation()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Navifox");
        Directory.CreateDirectory(directory);
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(Path.Combine(directory, ".keyring.lock"), new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                });
            }
            catch (IOException) when (deadline.Elapsed < TimeSpan.FromSeconds(35)) { Thread.Sleep(100); }
        }
    }

    private static (int ExitCode, string Output, string Error) Run(string[] arguments, string? input = null)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(SecretTool)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        } };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null) process.StandardInput.WriteLine(input);
        process.StandardInput.Close();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("Il portachiavi Linux non risponde. Sblocca il portachiavi della sessione e riprova.");
        }
        return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult().Trim());
    }
}
