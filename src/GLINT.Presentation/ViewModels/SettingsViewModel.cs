using System.Collections.ObjectModel;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GLINT.Core.AI;
using GLINT.Core.Settings;

namespace GLINT.Presentation.ViewModels;

public sealed partial class SettingsViewModel(ISettingsStore settings, ISecretStore secrets, IChatModel model, IAutoStart autoStart) : ObservableObject
{
    public ObservableCollection<string> AvailableModels { get; } = [];

    /// <summary>Write-only input. The stored key is never read back into the UI.</summary>
    [ObservableProperty] public partial string ApiKeyInput { get; set; } = "";
    [ObservableProperty] public partial bool HasStoredKey { get; private set; }
    [ObservableProperty] public partial string Model { get; set; } = "";
    /// <summary>Empty = same as <see cref="Model"/>.</summary>
    [ObservableProperty] public partial string ActionModel { get; set; } = "";
    [ObservableProperty] public partial double Temperature { get; set; }
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial string HomeCity { get; set; } = "";
    [ObservableProperty] public partial bool ShowOrb { get; set; }
    /// <summary>Index into cursor sparkle / orb.</summary>
    [ObservableProperty] public partial int CompanionIndex { get; set; }
    [ObservableProperty] public partial string LocalModel { get; set; } = "";
    [ObservableProperty] public partial bool VoiceSeesScreen { get; set; }
    [ObservableProperty] public partial bool OrbFollowsCursor { get; set; }
    [ObservableProperty] public partial bool GlintVoice { get; set; }
    [ObservableProperty] public partial bool WebSearch { get; set; }
    public IReadOnlyList<string> VoiceLabels { get; } = [.. GlintSettings.Voices.Select(v => v.Label)];
    /// <summary>Index into <see cref="VoiceLabels"/>.</summary>
    [ObservableProperty] public partial int VoiceIndex { get; set; }
    [ObservableProperty] public partial string TalkHotkey { get; set; } = "";
    [ObservableProperty] public partial string SelectionHotkey { get; set; } = "";
    [ObservableProperty] public partial bool AllowControl { get; set; }
    [ObservableProperty] public partial bool StartWithWindows { get; set; }
    [ObservableProperty] public partial bool MorningBrief { get; set; }
    [ObservableProperty] public partial bool NightlyRecap { get; set; }
    [ObservableProperty] public partial bool SleepNudge { get; set; }
    /// <summary>Index into Gentle / Friendly / No filter.</summary>
    [ObservableProperty] public partial int LockInTone { get; set; }
    /// <summary>Comma-separated, edited as text.</summary>
    [ObservableProperty] public partial string Distractions { get; set; } = "";
    [ObservableProperty] public partial bool GameMode { get; set; }
    /// <summary>Index into default mail app / Gmail.</summary>
    [ObservableProperty] public partial int MailApp { get; set; }
    /// <summary>Hours 0–23 (bound to hour pickers by index).</summary>
    [ObservableProperty] public partial int QuietFromHour { get; set; }
    [ObservableProperty] public partial int QuietUntilHour { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; private set; }
    [ObservableProperty] public partial bool IsStatusError { get; private set; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var s = settings.Current;
        // The list must hold the model before the editable picker gets its text, or the picker shows blank.
        if (!AvailableModels.Contains(s.Model)) AvailableModels.Add(s.Model);
        (Model, ActionModel, Temperature, UserName, ShowOrb) = (s.Model, s.ActionModel ?? "", s.Temperature, s.UserName ?? "", s.ShowOrb);
        (LocalModel, VoiceSeesScreen, OrbFollowsCursor) = (s.LocalModel ?? "", s.VoiceSeesScreen, s.OrbFollowsCursor);
        (TalkHotkey, SelectionHotkey, AllowControl, StartWithWindows) = (s.TalkHotkey, s.SelectionHotkey, s.AllowControl, autoStart.IsEnabled);
        (MorningBrief, NightlyRecap, QuietFromHour, QuietUntilHour) = (s.MorningBrief, s.NightlyRecap, s.QuietFromHour, s.QuietUntilHour);
        (SleepNudge, GlintVoice, WebSearch, HomeCity) = (s.SleepNudge, s.GlintVoice, s.WebSearch, s.HomeCity ?? "");
        CompanionIndex = (int)s.Companion;
        VoiceIndex = Math.Max(0, GlintSettings.Voices.ToList().FindIndex(v => v.Name.Equals(s.VoiceName, StringComparison.OrdinalIgnoreCase)));
        (LockInTone, Distractions, GameMode, MailApp) = ((int)s.LockInTone, string.Join(", ", s.Distractions), s.GameMode, (int)s.MailApp);
        try { HasStoredKey = await secrets.GetAsync(SecretNames.GeminiApiKey, ct) is not null; }
        catch (PlatformNotSupportedException ex) { SetStatus(ex.Message, error: true); }
    }

    [RelayCommand]
    private async Task SaveAsync(CancellationToken ct)
    {
        if (!Hotkey.TryParse(TalkHotkey, out var talkKey) || !Hotkey.TryParse(SelectionHotkey, out var selectionKey))
        {
            SetStatus("Keys must be modifiers plus one key, like Ctrl+Alt+G or Win+Shift+F9.", error: true);
            return;
        }
        if (talkKey == selectionKey)
        {
            SetStatus("The talk and selected-text keys must be different.", error: true);
            return;
        }
        (TalkHotkey, SelectionHotkey) = (talkKey.ToString(), selectionKey.ToString());
        try
        {
            if (!string.IsNullOrWhiteSpace(ApiKeyInput))
            {
                await secrets.SetAsync(SecretNames.GeminiApiKey, ApiKeyInput, ct);
                ApiKeyInput = "";
                HasStoredKey = true;
            }
            if (StartWithWindows != autoStart.IsEnabled) autoStart.SetEnabled(StartWithWindows);
            await settings.SaveAsync(settings.Current with
            {
                Model = Model, ActionModel = string.IsNullOrWhiteSpace(ActionModel) ? null : ActionModel.Trim(),
                Temperature = Temperature, UserName = UserName, ShowOrb = ShowOrb,
                Companion = (CompanionStyle)Math.Clamp(CompanionIndex, 0, 1),
                LocalModel = LocalModel, VoiceSeesScreen = VoiceSeesScreen, OrbFollowsCursor = OrbFollowsCursor,
                TalkHotkey = TalkHotkey, SelectionHotkey = SelectionHotkey, AllowControl = AllowControl,
                MorningBrief = MorningBrief, NightlyRecap = NightlyRecap, QuietFromHour = QuietFromHour, QuietUntilHour = QuietUntilHour,
                SleepNudge = SleepNudge, GlintVoice = GlintVoice, WebSearch = WebSearch, HomeCity = HomeCity, GameMode = GameMode,
                VoiceName = GlintSettings.Voices[Math.Clamp(VoiceIndex, 0, GlintSettings.Voices.Count - 1)].Name, MailApp = (Core.Settings.MailApp)Math.Clamp(MailApp, 0, 1),
                LockInTone = (Core.Focus.LockInTone)Math.Clamp(LockInTone, 0, 2),
                Distractions = [.. Distractions.Split([',', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]
            }, ct);
            SetStatus("Saved.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or SecurityException)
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
            var (current, action) = (Model, ActionModel);
            AvailableModels.Clear();
            foreach (var m in models) AvailableModels.Add(m);
            if (!AvailableModels.Contains(current)) AvailableModels.Insert(0, current);
            (Model, ActionModel) = (current, action); // clearing the list blanks editable combo boxes bound to it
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
