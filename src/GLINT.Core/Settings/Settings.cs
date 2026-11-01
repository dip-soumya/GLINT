namespace GLINT.Core.Settings;

public sealed record GlintSettings
{
    public const string DefaultModel = "gemini-flash-latest";

    public string Model { get; init; } = DefaultModel;
    public double Temperature { get; init; } = 0.8;
    public bool ShowOrb { get; init; } = true;
    public string? UserName { get; init; }
    /// <summary>Last orb position in physical screen pixels; null = default corner.</summary>
    public int? OrbX { get; init; }
    public int? OrbY { get; init; }

    /// <summary>Clamps/repairs values loaded from disk so a hand-edited file can't break the app.</summary>
    public GlintSettings Normalize() => this with
    {
        Model = string.IsNullOrWhiteSpace(Model) ? DefaultModel : Model.Trim(),
        Temperature = double.IsFinite(Temperature) ? Math.Clamp(Temperature, 0, 2) : 0.8,
        UserName = string.IsNullOrWhiteSpace(UserName) ? null : UserName.Trim()[..Math.Min(UserName.Trim().Length, 64)]
    };
}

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
