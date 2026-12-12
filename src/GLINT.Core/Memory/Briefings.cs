using System.Globalization;
using System.Text;
using GLINT.Core.AI;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Memory;

/// <summary>Writes the spoken morning brief and nightly recap. Null means "nothing worth saying today".</summary>
public interface IDailyBriefings
{
    Task<string?> MorningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default);
    Task<string?> EveningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// Facts are gathered in code (dates are never left to the model); the model only turns them into a few warm,
/// spoken sentences. If the model is unavailable, a plain template is used so the brief still happens.
/// </summary>
public sealed partial class DailyBriefings(IChatModel model, IConversationStore conversations, ISettingsStore settings,
    ILogger<DailyBriefings> logger) : IDailyBriefings
{
    internal const int LookAheadDays = 7;
    internal const int MaxDayMessages = 40;

    public async Task<string?> MorningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        var (todayLines, soonLines) = (Agenda(items, today, today), Agenda(items, today.AddDays(1), today.AddDays(LookAheadDays), today));
        if (todayLines.Count == 0 && soonLines.Count == 0) return null;

        var facts = new StringBuilder();
        facts.Append(CultureInfo.InvariantCulture, $"Today is {now:dddd d MMMM}.\nToday:\n");
        Lines(facts, todayLines, "(nothing scheduled)");
        facts.Append("Coming days:\n");
        Lines(facts, soonLines, "(nothing)");
        return await WriteAsync("""
            Write GLINT's spoken good-morning brief for the user from the facts below. Two to four short sentences, warm and
            natural like a friend: today first (who to wish, what's on), then the coming days, then one short encouraging line.
            Plain text only: no lists, Markdown, emojis or dates in digits. Don't add anything that isn't in the facts.
            """, facts.ToString(), Fallback("Good morning!", todayLines, soonLines), ct);
    }

    public async Task<string?> EveningAsync(IReadOnlyList<MemoryItem> items, DateTimeOffset now, CancellationToken ct = default)
    {
        var tomorrow = DateOnly.FromDateTime(now.DateTime).AddDays(1);
        var tomorrowLines = Agenda(items, tomorrow, tomorrow, tomorrow.AddDays(-1));
        var said = await conversations.GetUserMessagesAsync(new DateTimeOffset(now.Date, now.Offset), MaxDayMessages, ct);
        if (said.Count == 0 && tomorrowLines.Count == 0) return null;

        var facts = new StringBuilder("What the user said to GLINT today (oldest first):\n");
        Lines(facts, [.. said.Reverse().Select(m => Shorten(m.Text, 200))], "(nothing)");
        facts.Append("Tomorrow:\n");
        Lines(facts, tomorrowLines, "(nothing scheduled)");
        return await WriteAsync("""
            Write GLINT's short spoken end-of-day recap for the user from the facts below. Two to four sentences, warm and honest
            like a friend: what they spent the day on (summarise the topics, don't quote), anything they said they would do that
            may still be open, and what's on tomorrow. If it's late, a gentle nudge to rest is welcome.
            Plain text only: no lists, Markdown or emojis. Don't add anything that isn't in the facts.
            """, facts.ToString(), tomorrowLines.Count == 0 ? null : Fallback("Quick recap.", [], tomorrowLines), ct);
    }

    private async Task<string?> WriteAsync(string instruction, string facts, string? fallback, CancellationToken ct)
    {
        var s = settings.Current;
        var system = instruction + (s.UserName is { } n ? $"\nThe user's name is {n}." : "");
        var request = new ChatRequest(s.Model, system, [ChatMessage.FromText(ChatRole.User, facts)], new GenerationOptions(Temperature: 0.7));
        try
        {
            var text = new StringBuilder();
            await foreach (var chunk in model.StreamAsync(request, ct)) text.Append(chunk.TextDelta);
            var result = text.ToString().Trim();
            return result.Length > 0 ? result : fallback;
        }
        catch (AiProviderException ex)
        {
            LogWriteFailed(logger, ex.Kind);
            return fallback;
        }
    }

    /// <summary>Birthdays, anniversaries and events within [from, to], soonest first, labelled relative to <paramref name="today"/> (default: from).</summary>
    internal static List<string> Agenda(IReadOnlyList<MemoryItem> items, DateOnly from, DateOnly to, DateOnly? today = null)
    {
        var now = today ?? from;
        var entries = new List<(DateOnly Date, TimeOnly Time, string Text)>();
        foreach (var m in items)
        {
            if (m.Birthday is { } b && Next(b, from) is var bd && bd <= to) entries.Add((bd, TimeOnly.MinValue, $"{m.Title}'s birthday{Rel(m)}{On(bd, now)}"));
            if (m.Anniversary is { } a && Next(a, from) is var ad && ad <= to) entries.Add((ad, TimeOnly.MinValue, $"{m.Title}'s anniversary{On(ad, now)}"));
            if (m.Kind == MemoryKind.Event && m.Date is { } d && d >= from && d <= to)
                entries.Add((d, m.Time ?? TimeOnly.MaxValue, m.Title + (m.Time is { } t ? $" at {t.ToString("h:mm tt", CultureInfo.InvariantCulture)}" : "") + On(d, now)));
        }
        return [.. entries.OrderBy(e => e.Date).ThenBy(e => e.Time).Select(e => e.Text)];

        static string Rel(MemoryItem m) => m.Relationship is { } r ? $" ({r})" : "";
        static string On(DateOnly date, DateOnly today) => (date.DayNumber - today.DayNumber) switch
        {
            0 => "",
            1 => " tomorrow",
            _ => $" on {date.ToString("dddd", CultureInfo.InvariantCulture)}"
        };
    }

    private static DateOnly Next(MonthDay day, DateOnly from)
    {
        var d = day.In(from.Year);
        return d >= from ? d : day.In(from.Year + 1);
    }

    private static string Fallback(string greeting, List<string> today, List<string> soon)
    {
        var sb = new StringBuilder(greeting);
        if (today.Count > 0) sb.Append(" Today: ").Append(string.Join("; ", today)).Append('.');
        if (soon.Count > 0) sb.Append(" Coming up: ").Append(string.Join("; ", soon)).Append('.');
        return sb.ToString();
    }

    private static void Lines(StringBuilder sb, List<string> lines, string empty)
    {
        if (lines.Count == 0) sb.Append("- ").Append(empty).Append('\n');
        foreach (var l in lines) sb.Append("- ").Append(l).Append('\n');
    }

    private static string Shorten(string s, int max)
    {
        var t = s.ReplaceLineEndings(" ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't write a briefing ({Kind}); using the plain version")]
    private static partial void LogWriteFailed(ILogger logger, AiErrorKind kind);
}
