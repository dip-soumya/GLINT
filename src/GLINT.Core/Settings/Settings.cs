namespace GLINT.Core.Settings;

public sealed record GlintSettings
{
    /// <summary>
    /// Lite: ~1.2 s to first token on the free tier (measured Nov 2026), vs ~5 s for 3.5-flash and up to ~110 s
    /// for the newest flash, which is unusable for voice. Users can pick a smarter model in Settings.
    /// </summary>
    public const string DefaultModel = "gemini-flash-lite-latest";

    /// <summary>
    /// Tried in order when the chosen cloud model is overloaded or rate-limited (free-tier 503s come and go). Separate
    /// models have separate load and quota: 3.1-flash-lite answers as fast as the default, 3.5-flash in ~7 s (Nov 2026).
    /// </summary>
    public static IReadOnlyList<string> BackupModels { get; } = ["gemini-3.1-flash-lite", "gemini-3.5-flash"];

    public string Model { get; init; } = DefaultModel;
    /// <summary>
    /// Model for doing things on the PC; null = <see cref="Model"/>. Lite models click exactly but plan sloppily (digits in the
    /// wrong order); gemini-3.5-flash got it right first time but took ~58 s on the free tier (Nov 2026).
    /// </summary>
    public string? ActionModel { get; init; }
    public double Temperature { get; init; } = 0.8;
    /// <summary>Show GLINT on screen at all (as <see cref="Companion"/>).</summary>
    public bool ShowOrb { get; init; } = true;
    /// <summary>How GLINT shows itself: a sparkle riding beside the mouse pointer, or the orb in a corner.</summary>
    public CompanionStyle Companion { get; init; } = CompanionStyle.Cursor;
    public string? UserName { get; init; }
    /// <summary>Where the user lives ("Kolkata, India"), for the weather and anything local.</summary>
    public string? HomeCity { get; init; }
    /// <summary>Last orb position in physical screen pixels; null = default corner.</summary>
    public int? OrbX { get; init; }
    public int? OrbY { get; init; }
    /// <summary>Attach a screenshot of the screen to each voice question.</summary>
    public bool VoiceSeesScreen { get; init; } = true;
    /// <summary>Look things up on the web (DuckDuckGo; only the search words leave the PC) when an answer needs current info.</summary>
    public bool WebSearch { get; init; } = true;
    /// <summary>Speak with GLINT's own voice (Kokoro, when its model is installed) instead of Windows' voice.</summary>
    public bool GlintVoice { get; init; } = true;
    /// <summary>Which of GLINT's voices speaks (a Kokoro voice name such as "af_heart").</summary>
    public string VoiceName { get; init; } = DefaultVoice;
    /// <summary>Speaking rate for GLINT's own voice; 1 is natural.</summary>
    public float VoiceSpeed { get; init; } = 1f;

    public const string DefaultVoice = "af_heart";

    /// <summary>GLINT's voices for the Settings picker: (name, what it sounds like).</summary>
    public static IReadOnlyList<(string Name, string Label)> Voices { get; } =
    [
        ("af_heart", "Heart: warm, friendly (American)"), ("af_bella", "Bella: bright, upbeat (American)"),
        ("af_nicole", "Nicole: soft, calm (American)"), ("af_sarah", "Sarah: clear, steady (American)"),
        ("af_nova", "Nova: crisp (American)"), ("bf_emma", "Emma: warm (British)"), ("bf_isabella", "Isabella: polished (British)"),
        ("hf_alpha", "Alpha: Indian English"), ("hf_beta", "Beta: Indian English, lighter")
    ];
    /// <summary>The orb hops next to the cursor while you talk to it.</summary>
    public bool OrbFollowsCursor { get; init; } = true;
    /// <summary>Ollama model used when the cloud model is unavailable or rate-limited; null = no fallback.</summary>
    public string? LocalModel { get; init; }
    /// <summary>Global push-to-talk combination, e.g. "Ctrl+Alt+G". See <see cref="Hotkey"/>.</summary>
    public string TalkHotkey { get; init; } = Hotkey.Default;
    /// <summary>Like the talk key, but first copies the selected text so you can ask about it.</summary>
    public string SelectionHotkey { get; init; } = Hotkey.DefaultSelection;
    /// <summary>GLINT may use the mouse, keyboard, apps and files when asked by voice (commands, downloads and replacing files still ask).</summary>
    public bool AllowControl { get; init; } = true;
    /// <summary>No spoken reminders from this hour (local, 0–23)…</summary>
    public int QuietFromHour { get; init; } = 23;
    /// <summary>…until this hour. Equal values disable quiet hours.</summary>
    public int QuietUntilHour { get; init; } = 8;
    /// <summary>Spoken good-morning brief (9:00–12:00) when something is coming up.</summary>
    public bool MorningBrief { get; init; } = true;
    /// <summary>Spoken end-of-day recap (21:00–23:00) when you talked to GLINT today or have plans tomorrow.</summary>
    public bool NightlyRecap { get; init; } = true;
    /// <summary>After midnight, while you're still at the PC, GLINT tells you (once) to go to sleep.</summary>
    public bool SleepNudge { get; init; } = true;
    /// <summary>How bluntly GLINT calls out distractions during a focus session.</summary>
    public Focus.LockInTone LockInTone { get; init; } = Focus.LockInTone.Friendly;
    /// <summary>Window titles / app names that count as drifting during a focus session (case-insensitive substrings).</summary>
    public IReadOnlyList<string> Distractions { get; init; } = DefaultDistractions;
    /// <summary>Quiet (and hide the orb) while a fullscreen game or video is in front.</summary>
    public bool GameMode { get; init; } = true;
    /// <summary>Where email drafts GLINT prepares open.</summary>
    public MailApp MailApp { get; init; } = MailApp.Default;

    public static readonly IReadOnlyList<string> DefaultDistractions =
        ["YouTube", "Instagram", "Netflix", "Reddit", "Twitter", "x.com", "Facebook", "Prime Video", "Hotstar", "Twitch", "TikTok", "Snapchat", "Steam", "Valorant"];

    /// <summary>Clamps/repairs values loaded from disk so a hand-edited file can't break the app.</summary>
    public GlintSettings Normalize() => this with
    {
        Model = string.IsNullOrWhiteSpace(Model) ? DefaultModel : Model.Trim(),
        ActionModel = string.IsNullOrWhiteSpace(ActionModel) ? null : ActionModel.Trim(),
        VoiceName = string.IsNullOrWhiteSpace(VoiceName) ? DefaultVoice : VoiceName.Trim(),
        VoiceSpeed = float.IsFinite(VoiceSpeed) ? Math.Clamp(VoiceSpeed, 0.7f, 1.5f) : 1f,
        LocalModel = string.IsNullOrWhiteSpace(LocalModel) ? null : LocalModel.Trim(),
        TalkHotkey = Hotkey.TryParse(TalkHotkey, out var talk) ? talk.ToString() : Hotkey.Default,
        SelectionHotkey = Hotkey.TryParse(SelectionHotkey, out var selection) ? selection.ToString() : Hotkey.DefaultSelection,
        Distractions = Distractions is null ? DefaultDistractions
            : [.. Distractions.Select(d => d?.Trim() ?? "").Where(d => d.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).Take(100)],
        LockInTone = Enum.IsDefined(LockInTone) ? LockInTone : Focus.LockInTone.Friendly,
        MailApp = Enum.IsDefined(MailApp) ? MailApp : MailApp.Default,
        Companion = Enum.IsDefined(Companion) ? Companion : CompanionStyle.Cursor,
        QuietFromHour = Math.Clamp(QuietFromHour, 0, 23),
        QuietUntilHour = Math.Clamp(QuietUntilHour, 0, 23),
        Temperature = double.IsFinite(Temperature) ? Math.Clamp(Temperature, 0, 2) : 0.8,
        UserName = string.IsNullOrWhiteSpace(UserName) ? null : UserName.Trim()[..Math.Min(UserName.Trim().Length, 64)],
        HomeCity = string.IsNullOrWhiteSpace(HomeCity) ? null : HomeCity.Trim()[..Math.Min(HomeCity.Trim().Length, 80)]
    };
}

public enum CompanionStyle { Cursor, Orb }

/// <summary>Default = whatever handles mailto: links in Windows (e.g. Outlook).</summary>
public enum MailApp { Default, Gmail }

public interface ISettingsStore
{
    GlintSettings Current { get; }
    event EventHandler<GlintSettings>? Changed;
    Task SaveAsync(GlintSettings settings, CancellationToken ct = default);
}

/// <summary>Encrypted-at-rest storage for credentials. Values must never be logged.</summary>
public interface ISecretStore
{
    Task<string?> GetAsync(string name, CancellationToken ct = default);
    Task SetAsync(string name, string value, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
}

public static class SecretNames
{
    public const string GeminiApiKey = "gemini-api-key";
}
