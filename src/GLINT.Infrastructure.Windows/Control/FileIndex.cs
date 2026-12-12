using System.Data.OleDb;
using GLINT.Core.Agent;

namespace GLINT.Infrastructure.Windows.Control;

/// <summary>
/// Finds the user's files through the Windows Search index (file names and text, PDFs included; ~0.1 s), or, when the
/// index isn't available, by scanning file names in the user's folders. Everything stays on the PC.
/// </summary>
internal static class FileIndex
{
    internal const int MaxResults = 25;
    private const int MaxScanned = 200;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);
    private static readonly string[] SkipDirs =
        [@"\AppData\", @"\node_modules\", @"\.git\", @"\bin\", @"\obj\", @"\$Recycle.Bin\", @":\Windows\", @"\Program Files", @"\ProgramData\"];
    private static readonly HashSet<string> SkipExtensions = new(StringComparer.OrdinalIgnoreCase) { ".lnk", ".url", ".ini", ".tmp", ".db", ".dat", ".log" };

    /// <param name="folders">Searched by name when the index is unavailable.</param>
    public static async Task<IReadOnlyList<FoundFile>> FindAsync(FileQuery query, IEnumerable<string> folders, CancellationToken ct)
    {
        var words = query.Words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<(FoundFile File, int Rank)> hits;
        try { hits = await Task.Run(() => Indexed(query, words), ct).WaitAsync(Limit, ct); }
        catch (Exception ex) when (ex is OleDbException or InvalidOperationException or TimeoutException)
        {
            hits = await Task.Run(() => Scan(query, words, folders, ct), ct);
        }
        // Words in the name beat words in the text; then the index's own rank and the newest ("the last COA PDF": newest first).
        var byName = hits.OrderByDescending(h => words.Count(w => Path.GetFileName(h.File.Path).Contains(w, StringComparison.OrdinalIgnoreCase)));
        var ranked = query.Newest ? byName.ThenByDescending(h => h.File.Modified).ThenByDescending(h => h.Rank)
            : byName.ThenByDescending(h => h.Rank).ThenByDescending(h => h.File.Modified);
        return [.. ranked.Select(h => h.File).Take(MaxResults)];
    }

    private static List<(FoundFile, int)> Indexed(FileQuery query, string[] words)
    {
        using var connection = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
        connection.Open();
        var found = Query(connection, query, words);
        if (found.Count > 0 || words.Length == 1) return found;
        // "coa assignment unit 3": when nothing has every word, allow one to be missing (each query is ~15 ms). One of the
        // rest must be in the name, or a lone common word ("notes", "nothing") would match half the PC by its text.
        return [.. words.SelectMany(skip => Query(connection, query, [.. words.Where(w => w != skip)]))
            .Where(h => words.Any(w => Path.GetFileName(h.Item1.Path).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(h => h.Item1.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <remarks>Words are letters, digits and . - _ only (<see cref="FileQuery.Parse"/>), so they can't break out of the quotes.</remarks>
    private static List<(FoundFile, int)> Query(OleDbConnection connection, FileQuery query, string[] words)
    {
        var match = string.Join(" AND ",
            words.Select(w => $"(CONTAINS(System.FileName, '\"{w}*\"') OR CONTAINS(System.Search.Contents, '\"{w}\"'))"));
        var kinds = FileQuery.Extensions(query.Kind) is { Count: > 0 } extensions
            ? " AND (" + string.Join(" OR ", extensions.Select(e => $"System.FileExtension = '{e}'")) + ")"
            : "";
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // built from sanitised words and fixed extensions
        command.CommandText = "SELECT TOP 60 System.ItemPathDisplay, System.Search.Rank FROM SYSTEMINDEX " +
            $"WHERE SCOPE='file:' AND System.ItemType <> 'Directory' AND ({match}){kinds} ORDER BY System.Search.Rank DESC";
#pragma warning restore CA2100
        using var reader = command.ExecuteReader();
        var found = new List<(FoundFile, int)>();
        while (reader.Read())
        {
            // The index can lag behind deletions, so only files that still exist count.
            if (reader[0] is not string path || Skipped(path) || !File.Exists(path)) continue;
            found.Add((new FoundFile(path, File.GetLastWriteTimeUtc(path)), reader[1] is int rank ? rank : 0));
        }
        return found;
    }

    private static List<(FoundFile, int)> Scan(FileQuery query, string[] words, IEnumerable<string> folders, CancellationToken ct)
    {
        var extensions = FileQuery.Extensions(query.Kind);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var found = new List<(FoundFile, int)>();
        var until = Environment.TickCount64 + (long)Limit.TotalMilliseconds;
        var seen = 0;
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*", options))
            {
                if (++seen % 1000 == 0 && (Environment.TickCount64 > until || ct.IsCancellationRequested)) return found;
                if (Skipped(path) || (extensions.Count > 0 && !extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))) continue;
                var name = Path.GetFileName(path);
                if (!words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                found.Add((new FoundFile(path, File.GetLastWriteTimeUtc(path)), 0));
                if (found.Count >= MaxScanned) return found;
            }
        }
        return found;
    }

    private static bool Skipped(string path) =>
        SkipExtensions.Contains(Path.GetExtension(path)) || SkipDirs.Any(d => path.Contains(d, StringComparison.OrdinalIgnoreCase));
}
