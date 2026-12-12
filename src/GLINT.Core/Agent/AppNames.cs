namespace GLINT.Core.Agent;

/// <summary>Picks the installed app a spoken name means ("chrome" → "Google Chrome", "calc" → "Calculator").</summary>
public static class AppNames
{
    private static readonly string[] NotApps = ["uninstall", "readme", "release notes", "documentation", "help", "website", "manual"];

    /// <summary>The best match among <paramref name="names"/>, or null. Exact beats prefix beats whole words beats substring; shorter wins ties.</summary>
    public static string? Best(IEnumerable<string> names, string query)
    {
        ArgumentNullException.ThrowIfNull(names);
        var q = Squash(query);
        if (q.EndsWith("app", StringComparison.Ordinal) && q.Length > 5) q = q[..^3]; // "the spotify app"
        if (q.Length == 0) return null;
        var words = Words(query).Where(w => w is not ("the" or "app")).ToArray();
        return names
            .Where(IsApp)
            .Select(n => (Name: n, Rank: Rank(n, q, words)))
            .Where(m => m.Rank >= 0)
            .OrderBy(m => m.Rank).ThenBy(m => m.Name.Length)
            .Select(m => m.Name)
            .FirstOrDefault();
    }

    /// <summary>False for Start-menu entries that aren't apps a person opens (uninstallers, readmes, help links).</summary>
    public static bool IsApp(string name) => !NotApps.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase));

    private static int Rank(string name, string q, string[] queryWords)
    {
        var n = Squash(name);
        if (n == q) return 0;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 1;
        var nameWords = Words(name);
        var initials = string.Concat(nameWords.Select(w => w[0])); // "vs code" → Visual Studio Code
        if (queryWords.Length > 0 && queryWords.All(w => nameWords.Any(nw => nw.StartsWith(w, StringComparison.Ordinal))
                || (w.Length >= 2 && initials.Contains(w, StringComparison.Ordinal)))) return 2;
        return q.Length >= 3 && n.Contains(q, StringComparison.Ordinal) ? 3 : -1;
    }

    private static string Squash(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static string[] Words(string s) =>
        s.ToLowerInvariant().Split((char[])[' ', '-', '_', '.', '(', ')', ':'], StringSplitOptions.RemoveEmptyEntries);
}
