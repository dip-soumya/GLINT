namespace GLINT.Core.Agent;

public enum FileKind { Any, Pdf, Document, Spreadsheet, Presentation, Image, Video, Audio, Archive }

/// <summary>A file on this PC that matched a search.</summary>
public sealed record FoundFile(string Path, DateTimeOffset Modified);

/// <summary>What to look for: the words most likely in the file's name or text, optionally its kind, and whether the
/// newest match should win ("the last COA PDF").</summary>
public sealed record FileQuery(string Words, FileKind Kind, bool Newest = false)
{
    internal const int MaxWords = 6;

    private static readonly HashSet<string> RecentWords = new(StringComparer.OrdinalIgnoreCase) { "last", "latest", "newest", "recent", "new" };

    private static readonly Dictionary<string, FileKind> KindWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pdf"] = FileKind.Pdf, ["pdfs"] = FileKind.Pdf,
        ["document"] = FileKind.Document, ["doc"] = FileKind.Document, ["docx"] = FileKind.Document, ["word"] = FileKind.Document,
        ["spreadsheet"] = FileKind.Spreadsheet, ["excel"] = FileKind.Spreadsheet, ["xlsx"] = FileKind.Spreadsheet, ["csv"] = FileKind.Spreadsheet, ["sheet"] = FileKind.Spreadsheet,
        ["presentation"] = FileKind.Presentation, ["ppt"] = FileKind.Presentation, ["pptx"] = FileKind.Presentation, ["powerpoint"] = FileKind.Presentation, ["slides"] = FileKind.Presentation,
        ["image"] = FileKind.Image, ["photo"] = FileKind.Image, ["picture"] = FileKind.Image, ["screenshot"] = FileKind.Image,
        ["video"] = FileKind.Video, ["audio"] = FileKind.Audio, ["song"] = FileKind.Audio, ["recording"] = FileKind.Audio,
        ["archive"] = FileKind.Archive, ["zip"] = FileKind.Archive
    };

    /// <summary>Extensions (with the dot, lower case) for a kind; empty for <see cref="FileKind.Any"/>.</summary>
    public static IReadOnlyList<string> Extensions(FileKind kind) => kind switch
    {
        FileKind.Pdf => [".pdf"],
        FileKind.Document => [".docx", ".doc", ".pdf", ".odt", ".rtf", ".txt", ".md"], // people call PDFs documents too
        FileKind.Spreadsheet => [".xlsx", ".xls", ".csv", ".ods"],
        FileKind.Presentation => [".pptx", ".ppt", ".odp"],
        FileKind.Image => [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp"],
        FileKind.Video => [".mp4", ".mkv", ".mov", ".avi", ".webm"],
        FileKind.Audio => [".mp3", ".m4a", ".wav", ".flac", ".ogg", ".aac"],
        FileKind.Archive => [".zip", ".rar", ".7z", ".tar", ".gz"],
        _ => []
    };

    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase)
        { "my", "the", "a", "an", "file", "files", "folder", "that", "this", "please", "me", "for", "up", "of" };

    /// <summary>
    /// A search for something that couldn't be opened directly: a guessed path ("C:\…\Desktop\Resume.pdf" → "resume", PDF)
    /// or a description ("my resume"). Null for web addresses and when nothing searchable is left.
    /// </summary>
    public static FileQuery? FromTarget(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var t = target.Trim().Trim('"');
        if (t.Contains("://", StringComparison.Ordinal) || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return null;
        var name = t[(t.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && name.Length - dot <= 6 ? name[dot..].ToLowerInvariant() : "";
        var kind = extension.Length == 0 ? FileKind.Any
            : Enum.GetValues<FileKind>().FirstOrDefault(k => k != FileKind.Document && Extensions(k).Contains(extension),
                Extensions(FileKind.Document).Contains(extension) ? FileKind.Document : FileKind.Any);
        var stem = extension.Length > 0 ? name[..dot] : name;
        var words = string.Join(' ', stem.Split([' ', '_', '-', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => !Filler.Contains(w)));
        return Parse(words) is { } query ? query with { Kind = kind == FileKind.Any ? query.Kind : kind } : null;
    }

    /// <summary>
    /// "dbms assignment | pdf". A kind word among the search words ("dbms pdf") is taken as the kind when other words remain.
    /// Words are reduced to letters, digits and . - _ so they're safe in any query.
    /// </summary>
    public static FileQuery? Parse(string marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        var parts = marker.Split('|', 2);
        var kind = parts.Length > 1 && KindWords.TryGetValue(parts[1].Trim().TrimEnd('s'), out var k) ? k
            : parts.Length > 1 && KindWords.TryGetValue(parts[1].Trim(), out k) ? k : FileKind.Any;
        var words = parts[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => string.Concat(w.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')).Trim('.', '-', '_'))
            .Where(w => w.Length > 0).ToList();
        if (kind == FileKind.Any && words.Count > 1 && words.FirstOrDefault(KindWords.ContainsKey) is { } kindWord)
        {
            kind = KindWords[kindWord];
            words.Remove(kindWord);
        }
        var newest = words.Count > 1 && words.RemoveAll(RecentWords.Contains) > 0 && words.Count > 0;
        return words.Count == 0 ? null : new FileQuery(string.Join(' ', words.Take(MaxWords)).ToLowerInvariant(), kind, newest);
    }
}
