using System.Globalization;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Focus;

public sealed record FocusSession(DateTimeOffset StartedAt, DateTimeOffset EndsAt, string? Goal)
{
    public double Remaining(DateTimeOffset now)
        => Math.Clamp((EndsAt - now) / (EndsAt - StartedAt), 0, 1);
}

/// <summary>How hard GLINT calls you out when you drift during a focus session.</summary>
public enum LockInTone { Gentle, Friendly, NoFilter }

/// <summary>What's in front of the user right now. Read locally; never sent anywhere.</summary>
public sealed record ForegroundInfo(string ProcessName, string Title, bool IsFullscreen);

public interface IForegroundWatcher
{
    ForegroundInfo? Current();
}

/// <summary>
/// Focus sessions ("lock in until 6"): a timer the orb shows, a celebration at the end, and, if the user drifts to a
/// distraction for a couple of minutes, a spoken nudge in the tone they chose. Thread-safe; ticks on a background loop.
/// </summary>
public sealed partial class FocusService(IReminderDelivery delivery, IForegroundWatcher foreground, ISettingsStore settings,
    TimeProvider time, ILogger<FocusService> logger)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan DriftBeforeNudge = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan BetweenNudges = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private FocusSession? _session;
    private DateTimeOffset? _driftingSince, _lastNudge;
    private int _nudges;

    public FocusSession? Current { get { lock (_gate) return _session; } }

    /// <summary>Started, finished or stopped (any thread).</summary>
    public event EventHandler<FocusSession?>? Changed;

    public FocusSession Start(DateTimeOffset endsAt, string? goal)
    {
        var session = new FocusSession(time.GetLocalNow(), endsAt, goal);
        lock (_gate) (_session, _driftingSince, _lastNudge, _nudges) = (session, null, null, 0);
        Changed?.Invoke(this, session);
        return session;
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_session is null) return;
            _session = null;
        }
        Changed?.Invoke(this, null);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await TickAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { LogTickFailed(logger, ex); }
        }
    }

    internal async Task TickAsync(CancellationToken ct = default)
    {
        var session = Current;
        if (session is null) return;
        var now = time.GetLocalNow();

        if (now >= session.EndsAt)
        {
            var minutes = (int)Math.Round((session.EndsAt - session.StartedAt).TotalMinutes);
            if (!await delivery.TrySpeakAsync(Celebration(minutes, session.Goal), ct)) return; // busy: celebrate next tick
            lock (_gate) if (_session == session) _session = null;
            Changed?.Invoke(this, null);
            return;
        }

        var app = foreground.Current() is { } fg ? Distraction(fg, settings.Current.Distractions) : null;
        lock (_gate)
        {
            if (app is null) { _driftingSince = null; return; }
            _driftingSince ??= now;
            if (now - _driftingSince < DriftBeforeNudge || now - _lastNudge < BetweenNudges) return;
        }
        string text;
        lock (_gate) text = Nudge(settings.Current.LockInTone, app, session, _nudges);
        if (!await delivery.TrySpeakAsync(text, ct)) return;
        lock (_gate) (_lastNudge, _nudges) = (now, _nudges + 1);
        LogNudged(logger, app);
    }

    /// <summary>The distraction's display name if the foreground window matches one, else null.</summary>
    internal static string? Distraction(ForegroundInfo fg, IReadOnlyList<string> distractions)
    {
        foreach (var d in distractions)
            if (fg.Title.Contains(d, StringComparison.OrdinalIgnoreCase) || fg.ProcessName.Contains(d, StringComparison.OrdinalIgnoreCase))
                return d;
        return null;
    }

    internal static string Nudge(LockInTone tone, string app, FocusSession s, int count)
    {
        var until = Clock(s.EndsAt);
        var on = s.Goal is { } g ? g : "it";
        return (tone, count % 2) switch
        {
            (LockInTone.Gentle, 0) => $"Hey, you're in a focus session until {until}. Want to get back to {on}?",
            (LockInTone.Gentle, _) => $"Little reminder: focus time until {until}. {app} will still be there later.",
            (LockInTone.Friendly, 0) => $"That's a couple of minutes on {app}. You said {on} until {until}. Back to it?",
            (LockInTone.Friendly, _) => $"{app} again? Come on, you've got until {until}. Let's finish {on}.",
            (_, 0) => $"{app}? Seriously? Lock tf in. You've got until {until}.",
            _ => $"Close {app}. Right now. {until} isn't that far, finish {on} first."
        };
    }

    internal static string Celebration(int minutes, string? goal)
    {
        var length = minutes >= 60
            ? $"{minutes / 60} hour{(minutes >= 120 ? "s" : "")}{(minutes % 60 > 0 ? $" {minutes % 60} minutes" : "")}"
            : $"{minutes} minutes";
        return $"Focus session done! You locked in for {length}{(goal is { } g ? $" on {g}" : "")}. Take a proper break, you earned it.";
    }

    internal static string Clock(DateTimeOffset t) => t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Information, Message = "Lock-in nudge ({App})")]
    private static partial void LogNudged(ILogger logger, string app);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Focus check failed")]
    private static partial void LogTickFailed(ILogger logger, Exception ex);
}
