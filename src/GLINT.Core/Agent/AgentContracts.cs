using System.Text.RegularExpressions;
using GLINT.Core.Voice;

namespace GLINT.Core.Agent;

public enum MouseButton { Left, Right, Middle }

/// <summary>A top-level window the user can see, front to back.</summary>
public sealed record WindowInfo(string Title, string App);

/// <summary>A control in the front window from Windows' accessibility tree; bounds in physical screen pixels.</summary>
/// <param name="Near">For a button with a bare name ("Play", "More"): the names just before it, saying what it belongs to.</param>
public sealed record UiElement(string Role, string Name, int Left, int Top, int Width, int Height, bool Focused = false, string? Near = null);

/// <summary>
/// The PC GLINT operates for the user. Points are physical screen pixels. Every method throws
/// <see cref="ComputerActionException"/> (message safe to show the model) when the action can't be done.
/// </summary>
public interface IComputer
{
    Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default);
    Task ClickAsync(int x, int y, MouseButton button, int clicks, CancellationToken ct = default);
    Task DragAsync(int fromX, int fromY, int toX, int toY, CancellationToken ct = default);
    Task ScrollAsync(int x, int y, int notches, CancellationToken ct = default);
    /// <summary>Types text into the focused control; '\n' presses Enter.</summary>
    Task TypeAsync(string text, CancellationToken ct = default);
    /// <summary>Presses a key or combination such as "enter" or "ctrl+shift+s"; media keys are "playpause", "nexttrack",
    /// "prevtrack", "volumeup", "volumedown" and "volumemute".</summary>
    Task PressAsync(string keys, CancellationToken ct = default);
    /// <summary>Visible app windows (not GLINT's), front first.</summary>
    IReadOnlyList<WindowInfo> Windows();
    /// <summary>Visible controls in the front window (buttons, fields, links, list items…); empty when the app exposes none.</summary>
    Task<IReadOnlyList<UiElement>> ElementsAsync(CancellationToken ct = default);
    /// <summary>Brings the window whose title matches (exactly, else contains) to the front.</summary>
    Task FocusAsync(string title, CancellationToken ct = default);
    /// <summary>Asks the window whose title matches to close, like its X button (it may still ask to save).</summary>
    Task CloseAsync(string title, CancellationToken ct = default);
    /// <summary>Names of the apps installed on this PC (as the Start menu lists them), sorted.</summary>
    Task<IReadOnlyList<string>> InstalledAppsAsync(CancellationToken ct = default);
    /// <summary>The user's files whose name or text matches, best match first (at most a few dozen).</summary>
    Task<IReadOnlyList<FoundFile>> FindFilesAsync(FileQuery query, CancellationToken ct = default);
    /// <summary>Opens an app by name, a URL, a folder or a file.</summary>
    Task OpenAsync(string target, CancellationToken ct = default);
    /// <summary>Runs a PowerShell command and returns its (truncated) output.</summary>
    Task<string> RunAsync(string command, CancellationToken ct = default);
    /// <summary>Saves a web file to the Downloads folder and returns its path.</summary>
    Task<string> DownloadAsync(Uri url, string? fileName, CancellationToken ct = default);
    /// <summary>Text of a text/code file or a Word document (truncated).</summary>
    Task<string> ReadFileAsync(string path, CancellationToken ct = default);
    /// <summary>Creates or replaces a file; .docx becomes a Word document. Returns the full path.</summary>
    Task<string> WriteFileAsync(string path, string content, CancellationToken ct = default);
    /// <summary>Resolves a model-given path (~, %VARS%, relative = Documents) to a full path.</summary>
    string ResolvePath(string path);
    bool Exists(string path);
    /// <summary>Well-known folders the model can use, by name.</summary>
    IReadOnlyDictionary<string, string> Folders { get; }
}

/// <summary>Asks the user (not the model) whether a sensitive action may run.</summary>
public interface IActionApproval
{
    Task<bool> ConfirmAsync(string action, CancellationToken ct = default);
}

public sealed class ComputerActionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// How a conversational reply hands work to the agent: <c>[[do: the complete task]]</c> at its end.
/// The chat model decides when the user wants something done; the agent then does it while watching the screen.
/// Plain "open X" requests use <c>[[open: X]]</c> instead, and "find my X" <c>[[find: words | kind]]</c>, which
/// <see cref="Opener"/> handles at once without the agent.
/// </summary>
public static partial class TaskMarker
{
    internal const int MaxOpens = 5;

    /// <summary>The task handed to the computer agent with [[do: …]], or null.</summary>
    public static string? Find(string reply) => Of(reply, "do").FirstOrDefault();

    /// <summary>What the reply asked to open straight away with [[open: app, site, file or folder]].</summary>
    public static IReadOnlyList<string> Opens(string reply) => [.. Of(reply, "open").Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxOpens)];

    /// <summary>The file the reply asked to look for with [[find: words | kind]], or null.</summary>
    public static FileQuery? Search(string reply) => Of(reply, "find").Select(FileQuery.Parse).FirstOrDefault(q => q is not null);

    /// <summary>Media commands from [[media: play]], [[media: next]], [[media: volume up]]…, in order.</summary>
    public static IReadOnlyList<MediaCommand> Media(string reply) => [.. Of(reply, "media").Select(MediaOf).OfType<MediaCommand>().Take(MaxOpens)];

    private static MediaCommand? MediaOf(string word) => word.Trim().ToLowerInvariant() switch
    {
        "play" or "resume" or "start" or "unpause" => MediaCommand.Play,
        "pause" or "stop" => MediaCommand.Pause,
        "next" or "skip" or "next song" or "next track" => MediaCommand.Next,
        "previous" or "prev" or "back" or "previous song" or "previous track" => MediaCommand.Previous,
        "volume up" or "louder" or "up" => MediaCommand.VolumeUp,
        "volume down" or "quieter" or "softer" or "down" => MediaCommand.VolumeDown,
        "mute" or "unmute" => MediaCommand.Mute,
        _ => null
    };

    /// <summary>
    /// The user's request, when it asked GLINT to do something on the PC and the reply said it would (or only pointed at the
    /// spot) without handing anything over. Seen live: "play something" → "let's hit play right there [[point:…]]", twice,
    /// and nothing happened. Opening is left to <see cref="Opener"/>, which has its own fallback.
    /// </summary>
    public static string? Implied(string request, string reply)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reply);
        var asked = request.Split('\n')[0].Trim();
        if (Marker().IsMatch(InnerPoint().Replace(reply, "")) || ActionRequest().Match(asked) is not { Success: true } verb) return null;
        var said = PointMarkers.Strip(reply);
        var opening = said.Length > 120 ? said[..120] : said;
        var claims = ActionClaim().IsMatch(opening) || reply.Contains("[[point", StringComparison.OrdinalIgnoreCase);
        return claims && !said.Contains('?', StringComparison.Ordinal) && verb.Groups[1].Value is not ("open" or "launch") ? asked : null;
    }

    /// <summary>
    /// "Play Blinding Lights by The Weeknd" answered with a plain resume ([[media: play]] replays whatever was last on):
    /// the hands search for it instead. Null when the request names nothing in particular ("play some music") or the
    /// reply already handed over a task.
    /// </summary>
    public static string? NamedPlay(string request, string reply)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reply);
        if (Find(reply) is not null || !Media(reply).Contains(MediaCommand.Play)) return null;
        if (PlayWhat().Match(request.Split('\n')[0].Trim()) is not { Success: true } m) return null;
        var what = m.Groups["what"].Value.Trim().TrimEnd('.', '!', '?').Trim();
        if (what.Length < 2 || Unnamed().IsMatch(what)) return null;
        what = Filler().Replace(what, ""); // "something chill to sleep to" → "chill to sleep to"
        var app = m.Groups["app"].Success ? m.Groups["app"].Value.Trim() : "Spotify";
        var search = Uri.EscapeDataString(what);
        return app.StartsWith("youtube", StringComparison.OrdinalIgnoreCase)
            ? $"play \"{what}\" on YouTube: open youtube.com/results?search_query={search} and play the video that best fits"
            : app.Equals("spotify", StringComparison.OrdinalIgnoreCase)
                ? $"play \"{what}\" on Spotify: open spotify:search:{search} and play the result that best fits"
                : $"in {app}, search for \"{what}\" and play the top result";
    }

    [GeneratedRegex(@"^(?:(?:some|something|anything|a|an|the|my)\s+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Filler();

    [GeneratedRegex(@"\b(?:play|put on|throw on)\s+(?<what>.+?)(?:\s+(?:on|in)\s+(?<app>spotify|youtube(?: music)?|apple music|jiosaavn|gaana|soundcloud))?[.!?]*$", RegexOptions.IgnoreCase)]
    private static partial Regex PlayWhat();

    /// <summary>Requests that name no song in particular: those are a plain resume.</summary>
    [GeneratedRegex(@"^(?:(?:some|a|an|the|my|any|something|anything|it|that|this|again|back|more|nice|good|music|songs?|tunes?|for me|please|now|first|already|whatever)\s*)+$", RegexOptions.IgnoreCase)]
    private static partial Regex Unnamed();

    [GeneratedRegex(@"(?:^|[.!,;]\s+|\b(?:please|just|and|to|you|now|then|go)\s+)(play|pause|resume|stop|skip|click|press|hit|tap|type|close|scroll|select|send|reply|turn|switch|mute|unmute|minimi[sz]e|maximi[sz]e|save|download|install|delete|rename|move|paste|fill|start|search|open|launch)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ActionRequest();

    [GeneratedRegex(@"\b(let'?s|i'?ll|i will|i'?m|on it|doing|clicking|hitting|playing|pressing|typing|closing|starting|turning|skipping|pausing|sending|saving)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ActionClaim();

    public static string Strip(string text) => MarkerWithSpace().Replace(text, "");

    // A pointer written inside a task ("[[do: click [[point:5,5:Send]] and type hi]]") would otherwise end the task at its "]]"
    // and lose everything after it (seen live: the chat got clicked, the message never typed).
    private static IEnumerable<string> Of(string reply, string kind) => Marker().Matches(InnerPoint().Replace(reply, ""))
        .Where(m => m.Groups[1].Value.Equals(kind, StringComparison.OrdinalIgnoreCase))
        .Select(m => m.Groups[2].Value.Trim())
        .Where(v => v.Length > 0);

    /// <summary>What the reply asked to look up on the web with [[search: words]], or null.</summary>
    public static string? WebQuery(string reply) => Of(reply, "search").FirstOrDefault(q => q.Length >= 2);

    /// <summary>The place the reply asked the weather for with [[weather: city]], or null.</summary>
    public static string? WeatherPlace(string reply) => Of(reply, "weather").FirstOrDefault(p => p.Length >= 2);

    private const string Pattern = @"\[\[\s*(do|open|find|media|search|weather)\s*:\s*(.+?)\]\]";

    [GeneratedRegex(Pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Marker();

    [GeneratedRegex(@"[ \t]*\[\[\s*point\s*:[^\[\]]*\]\]", RegexOptions.IgnoreCase)]
    private static partial Regex InnerPoint();

    [GeneratedRegex(@"[ \t]*" + Pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex MarkerWithSpace();
}
