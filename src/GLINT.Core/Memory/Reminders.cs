using System.Globalization;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Memory;

/// <summary>A reminder that may be delivered while <c>DueAt ≤ now &lt; ExpiresAt</c>. <see cref="Key"/> makes it once-only.</summary>
public sealed record Reminder(string Key, long MemoryId, string Title, string Speech, DateTimeOffset DueAt, DateTimeOffset ExpiresAt);

/// <summary>Pure scheduling rules: which reminders are due right now. All times are the user's local time.</summary>
public static class ReminderPlanner
{
    public static readonly TimeOnly Morning = new(9, 0), Evening = new(19, 0);
    private static readonly TimeOnly EarliestEventAlert = new(6, 0);
    public const int GiftLeadDays = 3;

    public static IReadOnlyList<Reminder> Due(IEnumerable<MemoryItem> items, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(items);
        var today = DateOnly.FromDateTime(now.DateTime);
        var tomorrow = today.AddDays(1);
        var endOfToday = At(tomorrow, TimeOnly.MinValue, now);
        var all = new List<Reminder>();

        foreach (var m in items)
        {
            switch (m.Kind)
            {
                case MemoryKind.Person:
                    // Early enough to actually order something.
                    if (m.Birthday is { } bd && bd.In(today.AddDays(GiftLeadDays).Year) == today.AddDays(GiftLeadDays))
                        all.Add(new($"birthday-gift:{m.Id}:{today.AddDays(GiftLeadDays).Year}", m.Id, m.Title,
                            $"{m.Title}'s birthday is on {today.AddDays(GiftLeadDays).ToString("dddd", CultureInfo.InvariantCulture)}. Want some gift ideas?",
                            At(today, Evening, now), endOfToday));
                    Yearly(m, m.Birthday, "birthday", $"Hey, it's {m.Title}'s birthday today! Don't forget to wish them. Want help writing something?",
                        $"Heads up: {m.Title}'s birthday is tomorrow. Maybe sort out a gift or a plan tonight.");
                    Yearly(m, m.Anniversary, "anniversary", $"It's {m.Title}'s anniversary today. Make sure you wish them!",
                        $"Heads up: {m.Title}'s anniversary is tomorrow. Plan something nice?");
                    break;
                case MemoryKind.Event when m.Date is { } date:
                    var at = m.Time is { } t ? $" at {Clock(t)}" : "";
                    var starts = m.Time is { } st ? At(date, st, now) : At(date.AddDays(1), TimeOnly.MinValue, now);
                    if (date == tomorrow)
                    {
                        var offer = IsInterview(m) ? "Want to do a quick mock interview tonight? Just say yes." : "Want to prep tonight?";
                        all.Add(new($"event-eve:{m.Id}:{date:yyyy-MM-dd}", m.Id, m.Title, $"Reminder: {m.Title} is tomorrow{at}. {offer}",
                            At(today, Evening, now), endOfToday));
                    }
                    if (date == today)
                    {
                        // Early events get their "today" reminder earlier than the usual morning slot.
                        var morning = m.Time is { } mt && mt.AddMinutes(-90) < Morning ? Max(mt.AddMinutes(-90), EarliestEventAlert) : Morning;
                        all.Add(new($"event-day:{m.Id}:{date:yyyy-MM-dd}", m.Id, m.Title, $"Today's the day: {m.Title}{at}. You've got this.",
                            At(today, morning, now), starts));
                        if (m.Time is not null)
                            all.Add(new($"event-hour:{m.Id}:{date:yyyy-MM-dd}", m.Id, m.Title, $"{m.Title} starts in an hour. Time to get ready.",
                                starts.AddHours(-1), starts));
                    }
                    break;
            }
        }
        return [.. all.Where(r => r.DueAt <= now && now < r.ExpiresAt)];

        void Yearly(MemoryItem m, MonthDay? day, string kind, string onTheDay, string dayBefore)
        {
            if (day is not { } d) return;
            if (d.In(today.Year) == today)
                all.Add(new($"{kind}:{m.Id}:{today.Year}", m.Id, m.Title, onTheDay, At(today, Morning, now), endOfToday));
            if (d.In(tomorrow.Year) == tomorrow)
                all.Add(new($"{kind}-eve:{m.Id}:{tomorrow.Year}", m.Id, m.Title, dayBefore, At(today, Evening, now), endOfToday));
        }
    }

    internal static bool IsInterview(MemoryItem m)
        => m.Title.Contains("interview", StringComparison.OrdinalIgnoreCase) || m.Detail?.Contains("interview", StringComparison.OrdinalIgnoreCase) == true;

    private static DateTimeOffset At(DateOnly date, TimeOnly time, DateTimeOffset reference) => new(date.ToDateTime(time), reference.Offset);
    private static TimeOnly Max(TimeOnly a, TimeOnly b) => a > b ? a : b;
    private static string Clock(TimeOnly t) => t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture);
}

/// <summary>How reminders reach the user. Implementations marshal to the UI as needed.</summary>
public interface IReminderDelivery
{
    /// <summary>Speaks the reminder; false when GLINT is busy (listening/talking), so it is retried shortly.</summary>
    Task<bool> TrySpeakAsync(string text, CancellationToken ct = default);
    /// <summary>A visible notification (also lands in Windows' notification centre).</summary>
    void Show(string title, string text);
}

public interface IUserPresence
{
    /// <summary>Time since the user last touched the keyboard or mouse.</summary>
    TimeSpan IdleTime { get; }
}

/// <summary>
/// Background loop (every 30 s): delivers due reminders once each, by voice when the user is at the PC.
/// While they're away it shows a notification and keeps the spoken reminder for when they're back.
/// Nothing is spoken during quiet hours.
/// </summary>
public sealed partial class ReminderService(IMemoryStore store, IReminderDelivery delivery, IUserPresence presence,
    IDailyBriefings briefings, ISettingsStore settings, TimeProvider time, ILogger<ReminderService> logger,
    Focus.IForegroundWatcher? foreground = null)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(5);
    /// <summary>Morning brief window (starts with the birthday reminders, so it can include them) and recap window.</summary>
    internal static readonly (TimeOnly From, TimeOnly Until) BriefWindow = (ReminderPlanner.Morning, new TimeOnly(12, 0)),
        RecapWindow = (new TimeOnly(21, 0), new TimeOnly(23, 0));

    // A composed briefing is kept until it's spoken, so a busy GLINT doesn't re-ask the model every tick.
    private (string Key, string? Text)? _composed;

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try { await TickAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                LogTickFailed(logger, ex); // e.g. database briefly locked; try again next tick
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    internal async Task TickAsync(CancellationToken ct = default)
    {
        var now = time.GetLocalNow();
        // Game mode: nothing interrupts a fullscreen game or video; everything waits until it's closed.
        if (settings.Current.GameMode && foreground?.Current()?.IsFullscreen == true) return;
        // The sleep nudge is the one thing allowed in quiet hours: it only speaks while the user is actively at the PC.
        if (settings.Current.SleepNudge && !await SleepNudgeAsync(now, ct)) return;
        if (InQuietHours(now, settings.Current)) return;
        var items = await store.ListAsync(ct);
        var due = ReminderPlanner.Due(items, now);
        if (!await BriefingAsync(items, due, now, ct)) return; // GLINT busy: try everything again next tick
        foreach (var group in due.GroupBy(r => r.MemoryId))
        {
            var pending = new List<Reminder>();
            foreach (var r in group)
                if (!await store.WasRemindedAsync(r.Key, ct)) pending.Add(r);
            if (pending.Count == 0) continue;
            // Several due at once (e.g. GLINT started late): say only the most specific one.
            var pick = pending.MaxBy(r => r.DueAt)!;

            if (presence.IdleTime >= AwayAfter)
            {
                var shownKey = pick.Key + ":shown";
                if (await store.WasRemindedAsync(shownKey, ct)) continue;
                delivery.Show(pick.Title, pick.Speech);
                await store.MarkRemindedAsync(shownKey, pick.Speech, ct);
                continue;
            }
            if (!await delivery.TrySpeakAsync(pick.Speech, ct)) return; // busy: everything waits for the next tick
            delivery.Show(pick.Title, pick.Speech);
            foreach (var r in pending) await store.MarkRemindedAsync(r.Key, r.Speech, ct);
            LogDelivered(logger, pick.Key);
        }
    }

    /// <summary>
    /// The morning brief / nightly recap, once a day each, only while the user is at the PC. Today's birthday and event
    /// reminders are folded into the morning brief rather than said twice. Returns false when GLINT was too busy to speak.
    /// </summary>
    private async Task<bool> BriefingAsync(IReadOnlyList<MemoryItem> items, IReadOnlyList<Reminder> due, DateTimeOffset now, CancellationToken ct)
    {
        var s = settings.Current;
        var clock = TimeOnly.FromDateTime(now.DateTime);
        var date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool morning = s.MorningBrief && clock >= BriefWindow.From && clock < BriefWindow.Until,
             evening = s.NightlyRecap && clock >= RecapWindow.From && clock < RecapWindow.Until;
        if (!morning && !evening) return true;

        var key = (morning ? "brief:" : "recap:") + date;
        if (await store.WasRemindedAsync(key, ct) || presence.IdleTime >= AwayAfter) return true;

        if (_composed?.Key != key)
            _composed = (key, morning ? await briefings.MorningAsync(items, now, ct) : await briefings.EveningAsync(items, now, ct));
        if (_composed.Value.Text is not { } text)
        {
            await store.MarkRemindedAsync(key, "", ct); // nothing to say today; don't ask again
            return true;
        }
        if (!await delivery.TrySpeakAsync(text, ct)) return false;
        delivery.Show(morning ? "Good morning" : "Today's recap", text);
        await store.MarkRemindedAsync(key, text, ct);
        if (morning)
            foreach (var r in due.Where(r => r.Key.StartsWith("birthday:", StringComparison.Ordinal)
                || r.Key.StartsWith("anniversary:", StringComparison.Ordinal) || r.Key.StartsWith("event-day:", StringComparison.Ordinal)))
                await store.MarkRemindedAsync(r.Key, r.Speech, ct);
        _composed = null;
        LogDelivered(logger, key);
        return true;
    }

    internal static readonly TimeSpan ActiveWithin = TimeSpan.FromMinutes(2);
    internal static readonly TimeOnly NightEnds = new(5, 0), EventNudgeFrom = new(0, 30), GeneralNudgeFrom = new(2, 0);
    /// <summary>Events starting before this are "early tomorrow" for the sleep nudge.</summary>
    internal static readonly TimeOnly MorningCutoff = new(13, 0);

    /// <summary>
    /// After midnight, while the user is actively using the PC: once per night, tell them to sleep — firmly if something
    /// important is on in the morning (from 00:30), gently otherwise (from 02:00). Returns false when GLINT was busy.
    /// </summary>
    private async Task<bool> SleepNudgeAsync(DateTimeOffset now, CancellationToken ct)
    {
        var clock = TimeOnly.FromDateTime(now.DateTime);
        if (clock >= NightEnds || clock < EventNudgeFrom || presence.IdleTime >= ActiveWithin) return true;
        var today = DateOnly.FromDateTime(now.DateTime);
        var key = $"sleep:{today:yyyy-MM-dd}";
        if (await store.WasRemindedAsync(key, ct)) return true;

        var text = SleepNudge(await store.ListAsync(ct), today, clock);
        if (text is null) return true;
        if (!await delivery.TrySpeakAsync(text, ct)) return false;
        await store.MarkRemindedAsync(key, text, ct);
        LogDelivered(logger, key);
        return true;
    }

    internal static string? SleepNudge(IReadOnlyList<MemoryItem> items, DateOnly today, TimeOnly clock)
    {
        var said = clock.ToString("h:mm", CultureInfo.InvariantCulture);
        var early = items
            .Where(m => m.Kind == MemoryKind.Event && m.Date == today && (m.Time ?? TimeOnly.MinValue) < MorningCutoff)
            .OrderBy(m => m.Time ?? TimeOnly.MaxValue)
            .FirstOrDefault();
        if (early is not null)
            return early.Time is { } t
                ? $"It's {said}, and you've got {early.Title} at {t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt", CultureInfo.InvariantCulture)}. Go to sleep, seriously. We'll prep in the morning."
                : $"It's {said}, and {early.Title} is today. Get some sleep so you're sharp for it.";
        if (clock < GeneralNudgeFrom) return null;
        return (today.DayNumber % 3) switch
        {
            0 => $"It's {said}. Whatever you're working on will still be here tomorrow, and you'll do it better after some sleep.",
            1 => $"Hey, it's {said}. Wrap up what you're on and go to sleep. Future you will thank you.",
            _ => $"It's {said}. Save your work, close the laptop, sleep. That's the move."
        };
    }

    internal static bool InQuietHours(DateTimeOffset now, GlintSettings s)
    {
        var h = now.Hour;
        return s.QuietFromHour == s.QuietUntilHour ? false
            : s.QuietFromHour < s.QuietUntilHour ? h >= s.QuietFromHour && h < s.QuietUntilHour
            : h >= s.QuietFromHour || h < s.QuietUntilHour; // wraps midnight, e.g. 23 → 8
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Reminder delivered: {Key}")]
    private static partial void LogDelivered(ILogger logger, string key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reminder check failed")]
    private static partial void LogTickFailed(ILogger logger, Exception ex);
}
