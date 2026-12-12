using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GLINT.Core.AI;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Memory;

/// <summary>What conversations need from memory: context for the prompt, and a place to learn from what was said.</summary>
public interface IPersonalMemory
{
    /// <summary>A compact description of what GLINT knows, for the system instruction; null when it knows nothing yet.</summary>
    Task<string?> BuildContextAsync(DateTimeOffset now, CancellationToken ct = default);
    /// <summary>Learns from a user message in the background with the given model (default: the chat model); never throws.</summary>
    void Learn(string userText, string? model = null);
}

/// <summary>
/// GLINT's long-term memory of the user. Learning is a second, small model call per message that returns JSON
/// changes (save / update / forget); it uses the same model as the conversation, so nothing is shared that the
/// conversation didn't already share.
/// </summary>
public sealed partial class MemoryService(IMemoryStore store, IChatModel model, ISettingsStore settings, TimeProvider time, ILogger<MemoryService> logger)
    : IPersonalMemory, IDisposable
{
    internal const int MinMessageChars = 8;
    internal const int MaxMessageChars = 4_000;
    internal const int MaxContextChars = 8_000;
    internal static readonly TimeSpan EventLookBack = TimeSpan.FromDays(3), EventLookAhead = TimeSpan.FromDays(60);

    private readonly SemaphoreSlim _learnGate = new(1, 1);

    /// <summary>Raised after memories are added, changed or removed (any thread).</summary>
    public event EventHandler? Changed;

    public Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default) => store.ListAsync(ct);

    public async Task<MemoryItem> SaveAsync(MemoryItem item, CancellationToken ct = default)
    {
        var saved = await store.SaveAsync(item, ct);
        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await store.DeleteAsync(id, ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Learn(string userText, string? model = null) => _ = Task.Run(async () =>
    {
        try { await LearnAsync(userText, model); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogLearnFailed(logger, ex); // learning is best-effort; the conversation already succeeded
        }
    });

    /// <summary>Extracts and applies memory changes from one user message. Returns how many items changed.</summary>
    public Task<int> LearnAsync(string userText, CancellationToken ct = default) => LearnAsync(userText, null, ct);

    /// <summary>As above, with a specific model: private conversations learn on the same local model they talk to.</summary>
    public async Task<int> LearnAsync(string userText, string? modelName, CancellationToken ct = default)
    {
        var text = userText.Trim();
        if (text.Length < MinMessageChars) return 0;
        if (text.Length > MaxMessageChars) text = text[..MaxMessageChars];

        await _learnGate.WaitAsync(ct);
        try
        {
            var existing = await store.ListAsync(ct);
            var request = new ChatRequest(modelName ?? settings.Current.Model, ExtractionInstruction,
                [ChatMessage.FromText(ChatRole.User, BuildExtractionPrompt(existing, text, time.GetLocalNow()))],
                new GenerationOptions(Temperature: 0, MaxOutputTokens: 1_024, JsonOutput: true));
            var json = new StringBuilder();
            await foreach (var chunk in model.StreamAsync(request, ct)) json.Append(chunk.TextDelta);

            var changes = Parse(json.ToString());
            var count = await ApplyAsync(changes, existing, ct);
            if (count > 0)
            {
                LogLearned(logger, count);
                Changed?.Invoke(this, EventArgs.Empty);
            }
            return count;
        }
        finally { _learnGate.Release(); }
    }

    private async Task<int> ApplyAsync(Extraction changes, IReadOnlyList<MemoryItem> existing, CancellationToken ct)
    {
        var byId = existing.ToDictionary(m => m.Id);
        var count = 0;
        foreach (var id in changes.Forget ?? [])
        {
            if (!byId.Remove(id)) continue;
            await store.DeleteAsync(id, ct);
            count++;
        }
        foreach (var e in changes.Save ?? [])
        {
            if (ToItem(e) is not { } item) continue;
            // Prefer the id the model gave; otherwise merge into a same-named item of the same kind.
            var match = e.Id is { } id && byId.TryGetValue(id, out var m) ? m
                : byId.Values.FirstOrDefault(x => x.Kind == item.Kind && string.Equals(x.Title, item.Title, StringComparison.OrdinalIgnoreCase));
            var merged = match is null ? item : Merge(match, item);
            if (match is not null && merged == match) continue; // nothing new
            var saved = await store.SaveAsync(merged, ct);
            byId[saved.Id] = saved;
            count++;
        }
        return count;
    }

    private static MemoryItem Merge(MemoryItem old, MemoryItem update) => old with
    {
        Title = update.Title,
        Detail = update.Detail ?? old.Detail,
        Relationship = update.Relationship ?? old.Relationship,
        Birthday = update.Birthday ?? old.Birthday,
        Anniversary = update.Anniversary ?? old.Anniversary,
        Date = update.Date ?? old.Date,
        Time = update.Time ?? old.Time,
        Category = update.Category ?? old.Category
    };

    internal static MemoryItem? ToItem(ExtractedMemory e)
    {
        var title = Clean(e.Title, 120);
        if (title is null) return null;
        MemoryKind? kind = e.Kind?.Trim().ToUpperInvariant() switch
        {
            "PERSON" => MemoryKind.Person,
            "EVENT" => MemoryKind.Event,
            "FACT" => MemoryKind.Fact,
            "LESSON" => MemoryKind.Lesson,
            _ => null
        };
        if (kind is null) return null;
        DateOnly? date = DateOnly.TryParseExact(e.Date?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        TimeOnly? clock = TimeOnly.TryParseExact(e.Time?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
        if (kind == MemoryKind.Event && date is null) return null; // an event GLINT can't place in time can't be reminded
        return new MemoryItem
        {
            Kind = kind.Value,
            Title = title,
            Detail = Clean(e.Detail, 500),
            Relationship = kind == MemoryKind.Person ? Clean(e.Relationship, 60) : null,
            Birthday = kind == MemoryKind.Person && MonthDay.TryParse(e.Birthday, out var b) ? b : null,
            Anniversary = MonthDay.TryParse(e.Anniversary, out var a) ? a : null,
            Date = kind == MemoryKind.Event ? date : null,
            Time = kind == MemoryKind.Event ? clock : null,
            Category = kind == MemoryKind.Fact ? Clean(e.Category, 40)?.ToLowerInvariant() : null
        };
    }

    private static string? Clean(string? s, int max)
    {
        var t = s?.Trim();
        if (string.IsNullOrEmpty(t) || t.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
        return t.Length <= max ? t : t[..max];
    }

    internal static Extraction Parse(string json)
    {
        var t = json.Trim();
        // Tolerate a Markdown fence around the JSON, which some models add even in JSON mode.
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var start = t.IndexOf('{', StringComparison.Ordinal);
            var end = t.LastIndexOf('}');
            t = start >= 0 && end > start ? t[start..(end + 1)] : "{}";
        }
        try { return JsonSerializer.Deserialize(t, MemoryJson.Default.Extraction) ?? new Extraction(null, null); }
        catch (JsonException) { return new Extraction(null, null); }
    }

    private const string ExtractionInstruction = """
        You maintain the long-term memory of GLINT, a personal assistant, about its user. Read the user's latest message and
        decide what is worth remembering about the user's life: people they mention (name, relationship, birthday, anniversary,
        what they like), dated events (interviews, exams, trips, appointments, deadlines), and lasting facts (projects, goals,
        work, studies, preferences, important situations). Ignore general questions, small talk, opinions about the weather,
        and anything about GLINT's own replies. If the user explicitly asks to remember something, always save it.
        Also save lessons: anything the user teaches GLINT about how to do things or how to behave: instructions for next time,
        corrections, shortcuts, routines and workflows ("when I say study mode, open Notion and play lo-fi on Spotify",
        "my music is on Spotify, not YouTube", "don't ask before opening apps", "keep answers shorter", "improve how you X").
        A lesson's title is the instruction itself as one clear sentence GLINT can follow ("When the user says 'study mode',
        open Notion and play lo-fi on Spotify."); one lesson per instruction; a newer instruction on the same thing updates it.
        If they ask to forget something, list the matching ids in "forget". To update something already known, reuse its id.
        Resolve relative dates ("Friday", "next week", "tomorrow") against today's date. Couples such as parents can be one
        person entry (e.g. title "Mom and Dad", relationship "parents") with an anniversary.
        "detail" is only for extra information (what they like, how the user feels, notes) in a few words; never repeat the
        name, relationship, date or time there, and leave it out when there is nothing extra.
        Reply with JSON only, exactly this shape (omit unknown fields or use null):
        {"save":[{"id":null,"kind":"person|event|fact|lesson","title":"","detail":"","relationship":"","birthday":"MM-DD",
        "anniversary":"MM-DD","date":"YYYY-MM-DD","time":"HH:MM","category":""}],"forget":[]}
        When nothing is worth remembering, reply {"save":[],"forget":[]}.
        """;

    internal static string BuildExtractionPrompt(IReadOnlyList<MemoryItem> existing, string message, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Today is {now:dddd yyyy-MM-dd}, local time {now:HH:mm}.\n\nAlready known (id: memory):\n");
        if (existing.Count == 0) sb.Append("(nothing yet)\n");
        foreach (var m in existing) sb.Append(CultureInfo.InvariantCulture, $"{m.Id}: [{m.Kind.ToString().ToLowerInvariant()}] {m.Describe()}\n");
        sb.Append("\nUser's latest message:\n\"\"\"\n").Append(message).Append("\n\"\"\"");
        return sb.ToString();
    }

    public async Task<string?> BuildContextAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var items = await store.ListAsync(ct);
        var reminded = await store.RemindersSinceAsync(new DateTimeOffset(now.Date, now.Offset), ct); // since local midnight
        return items.Count == 0 && reminded.Count == 0 ? null : BuildContext(items, reminded, now);
    }

    internal static string BuildContext(IReadOnlyList<MemoryItem> items, IReadOnlyList<string> remindedToday, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        var sb = new StringBuilder("What you remember about the user from earlier conversations. Use it naturally; don't recite it unprompted:\n");
        Section("What the user taught you (always follow these)", Lessons(items), m => m.Describe());
        Section("People", items.Where(m => m.Kind == MemoryKind.Person), m => m.Describe() + Soon(m, today));
        Section("Upcoming and recent events", items
            .Where(m => m.Kind == MemoryKind.Event && m.Date is { } d
                && d >= today.AddDays(-(int)EventLookBack.TotalDays) && d <= today.AddDays((int)EventLookAhead.TotalDays))
            .OrderBy(m => m.Date), m => m.Describe() + When(m.Date!.Value, today));
        Section("About them", items.Where(m => m.Kind == MemoryKind.Fact), m => m.Describe());
        Section("Reminders you already gave today", remindedToday.Distinct(), s => s);
        var text = sb.ToString();
        return text.Length <= MaxContextChars ? text : text[..MaxContextChars] + "\n…";

        void Section<T>(string title, IEnumerable<T> source, Func<T, string> line)
        {
            var first = true;
            foreach (var item in source)
            {
                if (first) { sb.Append(title).Append(":\n"); first = false; }
                sb.Append("- ").Append(line(item)).Append('\n');
            }
        }
    }

    /// <summary>Lessons, newest first and capped, so the prompt stays small however much GLINT has learned.</summary>
    public static IEnumerable<MemoryItem> Lessons(IEnumerable<MemoryItem> items) =>
        items.Where(m => m.Kind == MemoryKind.Lesson).OrderByDescending(m => m.UpdatedAt).Take(MaxLessons);

    internal const int MaxLessons = 40;

    private static string Soon(MemoryItem person, DateOnly today)
    {
        var notes = new List<string>(2);
        if (person.Birthday is { } b && DaysUntil(b, today) is var db and <= 7) notes.Add($"birthday {Relative(db)}");
        if (person.Anniversary is { } a && DaysUntil(a, today) is var da and <= 7) notes.Add($"anniversary {Relative(da)}");
        return notes.Count == 0 ? "" : $" (note: {string.Join(", ", notes)})";
    }

    private static string When(DateOnly date, DateOnly today) => $" ({Relative(date.DayNumber - today.DayNumber)})";

    private static string Relative(int days) => days switch
    {
        0 => "today",
        1 => "tomorrow",
        -1 => "yesterday",
        < 0 => $"{-days} days ago",
        _ => $"in {days} days"
    };

    /// <summary>Days from <paramref name="today"/> to the next occurrence of a yearly date (0 = today).</summary>
    internal static int DaysUntil(MonthDay day, DateOnly today)
    {
        var next = day.In(today.Year);
        if (next < today) next = day.In(today.Year + 1);
        return next.DayNumber - today.DayNumber;
    }

    public void Dispose() => _learnGate.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory updated ({Count} changes)")]
    private static partial void LogLearned(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Learning from a message failed")]
    private static partial void LogLearnFailed(ILogger logger, Exception ex);
}

internal sealed record Extraction(List<ExtractedMemory>? Save, List<long>? Forget);

internal sealed record ExtractedMemory(long? Id, string? Kind, string? Title, string? Detail, string? Relationship,
    string? Birthday, string? Anniversary, string? Date, string? Time, string? Category);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(Extraction))]
internal sealed partial class MemoryJson : JsonSerializerContext;
