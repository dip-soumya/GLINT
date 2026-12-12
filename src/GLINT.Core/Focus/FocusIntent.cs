using System.Globalization;
using System.Text.RegularExpressions;

namespace GLINT.Core.Focus;

/// <summary>
/// Understands "lock in until 6", "focus on GLINT for 90 minutes", "pomodoro", "deep work for an hour" and
/// "stop focus". Parsed in code, not by the model, so the timer is exact and works offline.
/// </summary>
public static partial class FocusIntent
{
    public static readonly TimeSpan Pomodoro = TimeSpan.FromMinutes(25);
    public static readonly TimeSpan MaxSession = TimeSpan.FromHours(12);

    /// <summary>A request to start a session: when it ends, and what it's for (if said).</summary>
    public static bool TryParseStart(string text, DateTimeOffset now, out DateTimeOffset ends, out string? goal)
    {
        (ends, goal) = (default, null);
        var t = text.ToLowerInvariant().Replace('’', '\'');
        if (!Trigger().IsMatch(t)) return false;

        if (Goal().Match(t) is { Success: true } g) goal = g.Groups[1].Value.Trim();
        if (Duration().Match(t) is { Success: true } d && ParseDuration(d) is { } span) ends = now + span;
        else if (Until().Match(t) is { Success: true } u && ParseClock(u, now) is { } at) ends = at;
        else if (t.Contains("pomodoro", StringComparison.Ordinal)) ends = now + Pomodoro;
        else return false; // "I should focus more" isn't a session request

        return ends > now && ends - now <= MaxSession;
    }

    public static bool IsStop(string text) => Stop().IsMatch(text.ToLowerInvariant().Replace('’', '\''));

    private static TimeSpan? ParseDuration(Match m)
    {
        var amount = m.Groups["n"].Value switch
        {
            "a" or "an" or "one" => 1.0,
            "half an" or "half a" => 0.5,
            var n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0
        };
        if (amount <= 0) return null;
        return m.Groups["u"].Value.StartsWith('h') ? TimeSpan.FromHours(amount) : TimeSpan.FromMinutes(amount);
    }

    /// <summary>"until 6", "till 6:30 pm", "until 18:00": the next such time after now.</summary>
    private static DateTimeOffset? ParseClock(Match m, DateTimeOffset now)
    {
        var hour = int.Parse(m.Groups["h"].ValueSpan, CultureInfo.InvariantCulture);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].ValueSpan, CultureInfo.InvariantCulture) : 0;
        var ampm = m.Groups["ap"].Value;
        if (hour > 23 || minute > 59) return null;
        var candidates = ampm switch
        {
            "am" => new[] { hour % 12 },
            "pm" => new[] { hour % 12 + 12 },
            _ when hour >= 13 || hour == 0 => new[] { hour },
            _ => new[] { hour, (hour + 12) % 24 } // "until 6": whichever 6 comes next
        };
        var today = now.Date;
        return candidates
            .SelectMany(h => new[] { today.AddHours(h).AddMinutes(minute), today.AddDays(1).AddHours(h).AddMinutes(minute) })
            .Select(d => new DateTimeOffset(d, now.Offset))
            .Where(d => d > now)
            .Order()
            .First();
    }

    // Deliberately narrow: "I have work until 6" must not start a timer.
    [GeneratedRegex(@"\b(lock in|lock tf in|locking in|focus|focusing|focus mode|deep work|study session|pomodoro)\b")]
    private static partial Regex Trigger();

    [GeneratedRegex(@"\bfor\s+(?<n>\d+(?:\.\d+)?|an?|one|half an?)\s*(?<u>hours?|hrs?|h|minutes?|mins?|m)\b")]
    private static partial Regex Duration();

    [GeneratedRegex(@"\b(?:until|till|til|untill)\s+(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>am|pm)?\b")]
    private static partial Regex Until();

    [GeneratedRegex(@"\bon\s+(.{2,60}?)\s+(?:for|until|till|til)\b")]
    private static partial Regex Goal();

    [GeneratedRegex(@"\b(stop|end|cancel|finish|quit)\s+(the\s+)?(focus|focus session|session|timer|pomodoro|lock in)\b|\bdone (focusing|locking in)\b")]
    private static partial Regex Stop();
}
