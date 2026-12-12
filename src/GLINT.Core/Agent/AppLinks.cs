using System.Text.RegularExpressions;

namespace GLINT.Core.Agent;

/// <summary>
/// Sends web links for apps the user has installed to the app itself: they're signed in there, and often not on the web
/// (seen live: open.spotify.com asked for a login while the Spotify app was right there).
/// </summary>
public static partial class AppLinks
{
    /// <summary>The app's own link or name for <paramref name="target"/>, or null to open it as given.</summary>
    public static string? Prefer(string target, IEnumerable<string> installedApps)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(installedApps);
        var apps = installedApps.ToList();
        bool Has(string app) => apps.Any(a => a.Equals(app, StringComparison.OrdinalIgnoreCase));

        if (Spotify().Match(target.Trim()) is { Success: true } s && Has("Spotify"))
        {
            var kind = s.Groups["kind"].Value.ToLowerInvariant();
            var rest = s.Groups["rest"].Value.Split('?', '#')[0].Trim('/');
            return kind.Length == 0 || rest.Length == 0 ? "Spotify"
                : kind == "search" ? "spotify:search:" + rest
                : $"spotify:{kind}:{rest.Split('/')[0]}";
        }
        return WhatsAppWeb().IsMatch(target.Trim()) && Has("WhatsApp") ? "WhatsApp" : null;
    }

    [GeneratedRegex(@"^(?:https?://)?(?:open\.|www\.)?spotify\.com(?:/intl-[a-z-]+)?(?:/(?<kind>search|track|album|playlist|artist|show|episode)(?:/(?<rest>.*))?)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex Spotify();

    [GeneratedRegex(@"^(?:https?://)?web\.whatsapp\.com/?$", RegexOptions.IgnoreCase)]
    private static partial Regex WhatsAppWeb();
}
