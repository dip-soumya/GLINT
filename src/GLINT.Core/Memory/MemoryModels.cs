using System.Globalization;

namespace GLINT.Core.Memory;

/// <summary>Stored as a number, so new kinds go at the end.</summary>
/// <remarks>Lesson: how the user wants GLINT to do things, taught by them or learned by GLINT from a task that worked.</remarks>
public enum MemoryKind { Person, Event, Fact, Lesson }

/// <summary>A yearly date such as a birthday (the year is usually unknown and never needed).</summary>
public readonly record struct MonthDay(int Month, int Day)
{
    public static bool TryParse(string? text, out MonthDay value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        // Accept "MM-DD" and "YYYY-MM-DD" (the year is dropped).
        if (t.Length == 10 && t[4] == '-') t = t[5..];
        if (t.Length != 5 || t[2] != '-' ||
            !int.TryParse(t.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ||
            !int.TryParse(t.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var d)) return false;
        if (m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(2024, m)) return false; // 2024: allows 29 Feb
        value = new MonthDay(m, d);
        return true;
    }

    /// <summary>This date in <paramref name="year"/>; 29 Feb falls on 28 Feb in non-leap years.</summary>
    public DateOnly In(int year) => new(year, Month, Math.Min(Day, DateTime.DaysInMonth(year, Month)));

    public override string ToString() => $"{Month:00}-{Day:00}";
    public string ToDisplay() => new DateOnly(2024, Month, Day).ToString("d MMMM", CultureInfo.InvariantCulture);
}

/// <summary>
/// Something GLINT knows about the user's life. One flexible shape keeps storage and extraction simple:
/// people carry yearly dates, events carry a date (and maybe a time), facts carry a category.
/// </summary>
public sealed record MemoryItem
{
    public long Id { get; init; }
    public MemoryKind Kind { get; init; }
    /// <summary>Person's name, event title, or the fact itself in a few words.</summary>
    public required string Title { get; init; }
    public string? Detail { get; init; }
    public string? Relationship { get; init; }
    public MonthDay? Birthday { get; init; }
    public MonthDay? Anniversary { get; init; }
    public DateOnly? Date { get; init; }
    public TimeOnly? Time { get; init; }
    /// <summary>For facts: project, goal, preference, work, study, health, other…</summary>
    public string? Category { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }

    public string Describe()
    {
        var parts = new List<string>(4) { Title };
        if (Relationship is { } r) parts.Add($"({r})");
        if (Birthday is { } b) parts.Add($"birthday {b.ToDisplay()}");
        if (Anniversary is { } a) parts.Add($"anniversary {a.ToDisplay()}");
        if (Date is { } d) parts.Add(d.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture) + (Time is { } t ? $" {t:HH\\:mm}" : ""));
        if (Category is { } c && Kind == MemoryKind.Fact) parts.Add($"[{c}]");
        var text = string.Join(' ', parts);
        return Detail is { Length: > 0 } detail ? $"{text} — {detail}" : text;
    }
}

public interface IMemoryStore
{
    Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default);
    /// <summary>Inserts when <see cref="MemoryItem.Id"/> is 0, otherwise updates. Returns the stored item.</summary>
    Task<MemoryItem> SaveAsync(MemoryItem item, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);

    /// <summary>Reminder bookkeeping, so each reminder is delivered once even across restarts.</summary>
    Task<bool> WasRemindedAsync(string key, CancellationToken ct = default);
    Task MarkRemindedAsync(string key, string text, CancellationToken ct = default);
    /// <summary>Reminders delivered since <paramref name="since"/>, newest first.</summary>
    Task<IReadOnlyList<string>> RemindersSinceAsync(DateTimeOffset since, CancellationToken ct = default);
}
