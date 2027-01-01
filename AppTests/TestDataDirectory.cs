using System.Runtime.CompilerServices;

namespace Navifox.AppTests;

/// <summary>
/// I test non devono mai scrivere nelle impostazioni reali dell'utente: prima di tutto il resto si imposta una cartella dati temporanea.
/// Fanno eccezione le prove sui server veri, che leggono le connessioni salvate.
/// </summary>
internal static class TestDataDirectory
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        string[] realProfiles = ["NAVIFOX_COPY_IT", "NAVIFOX_PG_IT"];
        if (realProfiles.Any(name => Environment.GetEnvironmentVariable(name) == "1")) return;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NAVIFOX_DATA_DIR")))
            Environment.SetEnvironmentVariable("NAVIFOX_DATA_DIR", Path.Combine(Path.GetTempPath(), "navifox_apptests"));
    }

    public static bool IsTemporary => Navifox.Core.AppPaths.DataDirectory.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);
}
