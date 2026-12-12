namespace GLINT.Core.Agent;

public enum MediaCommand { Play, Pause, Next, Previous, VolumeUp, VolumeDown, Mute }

/// <summary>What a media app is playing (or has paused).</summary>
public sealed record NowPlaying(string Title, string? Artist, string App, bool Playing)
{
    /// <summary>"White Ferrari by Frank Ocean".</summary>
    public string Describe() => Artist is { Length: > 0 } a ? $"{Title} by {a}" : Title;
}

/// <summary>
/// The music and videos playing on this PC (Spotify, YouTube in a browser, VLC…), through the controls every media app
/// reports to Windows. Exact and instant, unlike clicking a player's buttons: "play" plays, it never toggles.
/// </summary>
public interface IMediaControl
{
    /// <summary>The current media session, preferring the app whose name contains <paramref name="app"/>; null when none.</summary>
    Task<NowPlaying?> NowPlayingAsync(string? app = null, CancellationToken ct = default);

    /// <summary>False when no app can take the command (nothing to play).</summary>
    Task<bool> SendAsync(MediaCommand command, string? app = null, CancellationToken ct = default);
}
