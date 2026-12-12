using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GLINT.Core.AI;
using GLINT.Core.Memory;

namespace GLINT.Presentation.ViewModels;

/// <summary>"What GLINT knows about me": browse, delete, and teach. Drive from the UI thread.</summary>
public sealed partial class MemoryViewModel(MemoryService memory) : ObservableObject
{
    public ObservableCollection<MemoryItem> People { get; } = [];
    public ObservableCollection<MemoryItem> Events { get; } = [];
    public ObservableCollection<MemoryItem> Facts { get; } = [];
    public ObservableCollection<MemoryItem> Lessons { get; } = [];

    /// <summary>Raised (on any thread) when memory changed elsewhere, e.g. learned from a conversation.</summary>
    public event EventHandler? ExternalChange
    {
        add => memory.Changed += value;
        remove => memory.Changed -= value;
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(TeachCommand))]
    public partial string Draft { get; set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; private set; } = true;
    [ObservableProperty] public partial string? StatusMessage { get; private set; }
    [ObservableProperty] public partial bool IsStatusError { get; private set; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var items = await memory.ListAsync(ct);
        Fill(People, items.Where(m => m.Kind == MemoryKind.Person));
        Fill(Events, items.Where(m => m.Kind == MemoryKind.Event).OrderByDescending(m => m.Date).ThenBy(m => m.Time));
        Fill(Facts, items.Where(m => m.Kind == MemoryKind.Fact));
        Fill(Lessons, items.Where(m => m.Kind == MemoryKind.Lesson).OrderByDescending(m => m.UpdatedAt));
        IsEmpty = items.Count == 0;

        static void Fill(ObservableCollection<MemoryItem> target, IEnumerable<MemoryItem> source)
        {
            target.Clear();
            foreach (var m in source) target.Add(m);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(MemoryItem? item)
    {
        if (item is null) return;
        await memory.DeleteAsync(item.Id);
        await LoadAsync();
    }

    /// <summary>Text fields for editing one memory. Dates use MM-DD (yearly) and YYYY-MM-DD so they can't be misread.</summary>
    public sealed record EditFields(string Title, string Detail, string Relationship, string Birthday, string Anniversary, string Date, string Time, string Category);

    public static EditFields FieldsOf(MemoryItem m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return new(m.Title, m.Detail ?? "", m.Relationship ?? "", m.Birthday?.ToString() ?? "", m.Anniversary?.ToString() ?? "",
            m.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", m.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "",
            m.Category ?? "");
    }

    /// <summary>Validates and builds the edited memory; returns an error message instead when a field is invalid.</summary>
    public static (MemoryItem? Item, string? Error) Apply(MemoryItem original, EditFields f)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(f);
        if (string.IsNullOrWhiteSpace(f.Title)) return (null, "The name or title can't be empty.");
        MonthDay? birthday = null, anniversary = null;
        if (f.Birthday.Trim().Length > 0)
            birthday = MonthDay.TryParse(f.Birthday, out var b) ? b : null;
        if (f.Birthday.Trim().Length > 0 && birthday is null) return (null, "Birthday must look like 03-04 (month-day).");
        if (f.Anniversary.Trim().Length > 0)
            anniversary = MonthDay.TryParse(f.Anniversary, out var a) ? a : null;
        if (f.Anniversary.Trim().Length > 0 && anniversary is null) return (null, "Anniversary must look like 12-12 (month-day).");
        DateOnly? date = null;
        if (f.Date.Trim().Length > 0)
        {
            if (!DateOnly.TryParseExact(f.Date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return (null, "Date must look like 2026-11-06.");
            date = d;
        }
        if (original.Kind == MemoryKind.Event && date is null) return (null, "An event needs a date.");
        TimeOnly? time = null;
        if (f.Time.Trim().Length > 0)
        {
            if (!TimeOnly.TryParseExact(f.Time.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                return (null, "Time must look like 11:00 (24-hour).");
            time = t;
        }
        return (original with
        {
            Title = f.Title.Trim(),
            Detail = NullIfEmpty(f.Detail),
            Relationship = original.Kind == MemoryKind.Person ? NullIfEmpty(f.Relationship) : null,
            Birthday = original.Kind == MemoryKind.Person ? birthday : null,
            Anniversary = anniversary,
            Date = original.Kind == MemoryKind.Event ? date : null,
            Time = original.Kind == MemoryKind.Event ? time : null,
            Category = original.Kind == MemoryKind.Fact ? NullIfEmpty(f.Category)?.ToLowerInvariant() : null
        }, null);

        static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    /// <summary>Saves an edit made on the page. Returns an error message for the dialog, or null on success.</summary>
    public async Task<string?> SaveEditAsync(MemoryItem original, EditFields fields)
    {
        var (item, error) = Apply(original, fields);
        if (item is null) return error;
        await memory.SaveAsync(item);
        await LoadAsync();
        SetStatus("Updated.", error: false);
        return null;
    }

    private bool CanTeach() => !string.IsNullOrWhiteSpace(Draft);

    /// <summary>Same path as conversation: GLINT decides what to save, update or forget from the sentence.</summary>
    [RelayCommand(CanExecute = nameof(CanTeach))]
    private async Task TeachAsync(CancellationToken ct)
    {
        var text = Draft.Trim();
        SetStatus("Remembering…", error: false);
        try
        {
            var changed = await memory.LearnAsync("Remember this: " + text, ct);
            Draft = "";
            SetStatus(changed > 0 ? "Got it." : "Nothing new to remember there. Try including a name or a date.", error: false);
            await LoadAsync(ct);
        }
        catch (AiProviderException ex) { SetStatus(ex.UserMessage, error: true); }
    }

    private void SetStatus(string message, bool error) => (StatusMessage, IsStatusError) = (message, error);
}
