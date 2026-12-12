using GLINT.Core.Agent;
using Windows.Media.Control;

namespace GLINT.Infrastructure.Windows.Control;

/// <summary>
/// Media control through Windows' system media sessions (what the volume flyout shows). Volume and mute, which belong to
/// Windows rather than an app, are the keyboard's media keys.
/// </summary>
public sealed class WindowsMedia(IComputer computer) : IMediaControl
{
    private const int VolumeStep = 5; // each key press is 2%

    public async Task<NowPlaying?> NowPlayingAsync(string? app = null, CancellationToken ct = default)
    {
        if (await SessionAsync(app, ct) is not { } session) return null;
        var playing = session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        try
        {
            var info = await session.TryGetMediaPropertiesAsync().AsTask(ct);
            return string.IsNullOrWhiteSpace(info?.Title) ? null
                : new NowPlaying(info.Title.Trim(), string.IsNullOrWhiteSpace(info.Artist) ? null : info.Artist.Trim(), AppName(session), playing);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { return null; }
    }

    public async Task<bool> SendAsync(MediaCommand command, string? app = null, CancellationToken ct = default)
    {
        switch (command)
        {
            case MediaCommand.VolumeUp or MediaCommand.VolumeDown:
                for (var i = 0; i < VolumeStep; i++) await computer.PressAsync(command == MediaCommand.VolumeUp ? "volumeup" : "volumedown", ct);
                return true;
            case MediaCommand.Mute:
                await computer.PressAsync("volumemute", ct);
                return true;
        }
        if (await SessionAsync(app, ct) is not { } session)
        {
            // No app has a session yet (e.g. a player that has only just started): the media key reaches it anyway.
            if (command is not (MediaCommand.Play or MediaCommand.Next or MediaCommand.Previous)) return false;
            await computer.PressAsync(command switch { MediaCommand.Next => "nexttrack", MediaCommand.Previous => "prevtrack", _ => "playpause" }, ct);
            return true;
        }
        try
        {
            return command switch
            {
                MediaCommand.Play => await session.TryPlayAsync().AsTask(ct),
                MediaCommand.Pause => await session.TryPauseAsync().AsTask(ct),
                MediaCommand.Next => await session.TrySkipNextAsync().AsTask(ct),
                _ => await session.TrySkipPreviousAsync().AsTask(ct)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { return false; }
    }

    private static async Task<GlobalSystemMediaTransportControlsSession?> SessionAsync(string? app, CancellationToken ct)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct);
            var sessions = manager.GetSessions();
            if (app is { Length: > 0 })
            {
                var named = sessions.FirstOrDefault(s => s.SourceAppUserModelId.Contains(app.Replace(" ", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase));
                if (named is not null) return named;
            }
            // Windows' own pick (the one the user last touched), else whatever is playing.
            return manager.GetCurrentSession() ?? (sessions.Count > 0 ? sessions[0] : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { return null; }
    }

    /// <summary>"Spotify.exe" / "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" → "Spotify"; browsers by their process name.</summary>
    private static string AppName(GlobalSystemMediaTransportControlsSession session)
    {
        var id = session.SourceAppUserModelId;
        var name = id.Contains('!', StringComparison.Ordinal) ? id[(id.IndexOf('!', StringComparison.Ordinal) + 1)..] : id;
        name = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return name.Length == 0 ? "a media app" : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
