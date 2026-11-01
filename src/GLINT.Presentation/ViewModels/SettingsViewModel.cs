using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GLINT.Core.AI;
using GLINT.Core.Settings;

namespace GLINT.Presentation.ViewModels;

public sealed partial class SettingsViewModel(ISettingsStore settings, ISecretStore secrets, IChatModel model) : ObservableObject
{
    public ObservableCollection<string> AvailableModels { get; } = [];

    /// <summary>Write-only input. The stored key is never read back into the UI.</summary>
    [ObservableProperty] public partial string ApiKeyInput { get; set; } = "";
    [ObservableProperty] public partial bool HasStoredKey { get; private set; }
    [ObservableProperty] public partial string Model { get; set; } = "";
    [ObservableProperty] public partial double Temperature { get; set; }
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial bool ShowOrb { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; private set; }
    [ObservableProperty] public partial bool IsStatusError { get; private set; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var s = settings.Current;
        (Model, Temperature, UserName, ShowOrb) = (s.Model, s.Temperature, s.UserName ?? "", s.ShowOrb);
        if (!AvailableModels.Contains(Model)) AvailableModels.Add(Model);
        try { HasStoredKey = await secrets.GetAsync(SecretNames.GeminiApiKey, ct) is not null; }
        catch (PlatformNotSupportedException ex) { SetStatus(ex.Message, error: true); }
    }

    [RelayCommand]
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(ApiKeyInput))
            {
                await secrets.SetAsync(SecretNames.GeminiApiKey, ApiKeyInput, ct);
                ApiKeyInput = "";
                HasStoredKey = true;
            }
            await settings.SaveAsync(settings.Current with
            {
                Model = Model, Temperature = Temperature, UserName = UserName, ShowOrb = ShowOrb
            }, ct);
            SetStatus("Saved.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            SetStatus($"Couldn't save: {ex.Message}", error: true);
        }
    }

    /// <summary>Saves any newly typed key, then verifies it by listing models (also fills the model picker).</summary>
    [RelayCommand]
    private async Task TestConnectionAsync(CancellationToken ct)
    {
        await SaveAsync(ct);
        if (IsStatusError) return;
        SetStatus("Testing connection…", error: false);
        try
        {
            var models = await model.ListModelsAsync(ct);
            var current = Model;
            AvailableModels.Clear();
            foreach (var m in models) AvailableModels.Add(m);
            if (!AvailableModels.Contains(current)) AvailableModels.Insert(0, current);
            Model = current;
            SetStatus($"Connected to {model.ProviderName} — {models.Count} models available.", error: false);
        }
        catch (AiProviderException ex) { SetStatus(ex.UserMessage, error: true); }
    }

    [RelayCommand]
    private async Task RemoveKeyAsync(CancellationToken ct)
    {
        await secrets.DeleteAsync(SecretNames.GeminiApiKey, ct);
        HasStoredKey = false;
        SetStatus("API key removed.", error: false);
    }

    private void SetStatus(string message, bool error) => (StatusMessage, IsStatusError) = (message, error);
}
