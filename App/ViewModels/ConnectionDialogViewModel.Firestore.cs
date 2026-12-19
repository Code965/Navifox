using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>
/// Connessione a Firestore: ID del progetto (campo «Host»), chiave del service account in formato JSON (salvata cifrata come password),
/// database (vuoto = «(default)») ed eventuale emulatore («emulatorHost=…» nei parametri avanzati).
/// </summary>
public partial class ConnectionDialogViewModel
{
    public bool IsFirestore => SelectedKind == DatabaseKind.Firestore;
    public bool ShowsSsh => !IsFirestore;

    /// <summary>La vista apre il selettore della chiave JSON e restituisce il percorso scelto.</summary>
    public Func<Task<string?>>? BrowseJsonFile { get; set; }

    public bool HasFirestoreKey => IsFirestore && !string.IsNullOrWhiteSpace(Password);

    public string FirestoreKeySummary
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Password)) return "Nessuna chiave: Navifox usa le credenziali predefinite di Google («gcloud auth application-default login»).";
            try
            {
                using var json = JsonDocument.Parse(Password);
                var email = json.RootElement.TryGetProperty("client_email", out var value) ? value.GetString() : null;
                return email is null ? "Chiave caricata." : $"Chiave caricata: {email}";
            }
            catch (JsonException) { return "Il testo salvato non è una chiave JSON valida: caricala di nuovo."; }
        }
    }

    /// <summary>Indirizzo dell'emulatore (host:porta), conservato come «emulatorHost=…» nei parametri avanzati.</summary>
    public string FirestoreEmulator
    {
        get => new ConnectionProfile { AdvancedParameters = AdvancedParameters }.FirestoreEmulatorHost ?? string.Empty;
        set
        {
            var others = AdvancedParameters.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(part => !part.StartsWith("emulatorHost", StringComparison.OrdinalIgnoreCase));
            AdvancedParameters = string.Join(";", string.IsNullOrWhiteSpace(value) ? others : others.Append($"emulatorHost={value.Trim()}"));
            OnPropertyChanged();
        }
    }

    partial void OnPasswordChanged(string value)
    {
        OnPropertyChanged(nameof(FirestoreKeySummary));
        OnPropertyChanged(nameof(HasFirestoreKey));
    }

    private void NotifyFirestoreFields()
    {
        OnPropertyChanged(nameof(IsFirestore));
        OnPropertyChanged(nameof(ShowsSsh));
        OnPropertyChanged(nameof(HasFirestoreKey));
        OnPropertyChanged(nameof(FirestoreKeySummary));
        OnPropertyChanged(nameof(FirestoreEmulator));
    }

    [RelayCommand]
    private async Task LoadFirestoreKeyAsync()
    {
        if (BrowseJsonFile is null) return;
        var path = await BrowseJsonFile();
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var text = await File.ReadAllTextAsync(path);
            using var json = JsonDocument.Parse(text);
            if (!json.RootElement.TryGetProperty("type", out var type) || type.GetString() != "service_account")
            {
                StatusMessage = "Il file non è la chiave di un service account: scaricala da Firebase › Impostazioni progetto › Account di servizio › Genera nuova chiave privata.";
                return;
            }
            Password = text;
            if (json.RootElement.TryGetProperty("project_id", out var project) && project.GetString() is { Length: > 0 } projectId)
            {
                if (string.IsNullOrWhiteSpace(Host) || Host == "localhost") Host = projectId;
                if (Name is "Nuova connessione" or "Firebase Firestore") Name = projectId;
            }
            StatusMessage = "Chiave caricata: verrà salvata cifrata insieme alla connessione.";
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            StatusMessage = $"Impossibile leggere la chiave: {error.Message}";
        }
    }

    [RelayCommand]
    private void ClearFirestoreKey() => Password = string.Empty;
}
