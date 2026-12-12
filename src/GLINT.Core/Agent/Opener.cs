using System.Globalization;
using System.Text.RegularExpressions;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GLINT.Core.Agent;

/// <param name="Say">One or two short sentences for the user (spoken, or added to the chat bubble).</param>
/// <param name="Note">What's saved in the conversation: <paramref name="Say"/> plus any other matching files, so a later
/// turn can open "the other one" by its path.</param>
public sealed record Opened(string Say, string Note);

/// <summary>
/// Opens what a reply asked for with [[open: …]] (apps, sites, files, folders) and [[find: words | kind]] (the best
/// matching file) straight away: no screenshot and no extra AI call, so "open Spotify" or "find my DBMS notes" takes a
/// moment instead of an agent loop. Works from voice and typed chat.
/// </summary>
public sealed partial class Opener(IComputer computer, ISettingsStore settings, TimeProvider time, ILogger<Opener> logger, IMediaControl? media = null)
{
    internal const int MaxListed = 8;
    internal static readonly TimeSpan PlayerStartLimit = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(400);

    /// <summary>Off when the user switched off "Let GLINT control this PC".</summary>
    public bool Enabled => settings.Current.AllowControl;

    /// <summary>The apps installed on this PC, for the reply to know what it can use; empty if they can't be listed.</summary>
    public async Task<IReadOnlyList<string>> InstalledAppsAsync(CancellationToken ct)
    {
        try { return await computer.InstalledAppsAsync(ct); }
        catch (ComputerActionException) { return []; }
    }

    /// <param name="request">What the user asked. When it's "open X" and the reply only claims to open it without a marker
    /// (seen live: "Opening it." and nothing happened), X is opened from the user's own words.</param>
    /// <param name="handsWillAct">GLINT's hands will carry out a task for this reply (voice): a resume that should have been a
    /// named song is then left to them (<see cref="TaskMarker.NamedPlay"/>).</param>
    /// <returns>What to tell the user; null when everything opened and nothing was searched for.</returns>
    public async Task<Opened?> OpenAsync(string reply, string? request, CancellationToken ct, bool handsWillAct = false)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (!Enabled) return null;
        var results = new List<(string Say, string Note)>();
        var targets = TaskMarker.Opens(reply);
        if (targets.Count == 0 && TaskMarker.Search(reply) is null && TaskMarker.Find(reply) is null && TaskMarker.Media(reply).Count == 0
            && !reply.Contains('?', StringComparison.Ordinal)
            && reply.Contains("open", StringComparison.OrdinalIgnoreCase) && request is not null && OpenRequest().Match(request.Trim()) is { Success: true } asked)
        {
            LogMarkerMissing(logger);
            targets = [asked.Groups["what"].Value.Trim()];
        }
        foreach (var target in targets)
        {
            try { await computer.OpenAsync(target, ct); }
            catch (ComputerActionException)
            {
                LogOpenFailed(logger); // never the target: it can be a private file name
                // A guessed path or a description ("my resume"): look for the file instead of reading the path out.
                if (FileQuery.FromTarget(target) is { } guess) results.Add(await FindAsync(guess, ct, $"I couldn't find {Stem(target)} on this PC."));
                else results.Add(($"I couldn't open {target}.", $"I couldn't open {target}."));
            }
        }
        if (TaskMarker.Search(reply) is { } query) results.Add(await FindAsync(query, ct));
        var player = targets.FirstOrDefault(t => !t.Contains('.', StringComparison.Ordinal) && !t.Contains('/', StringComparison.Ordinal)); // an app, not a site
        var namedSong = handsWillAct && request is not null && TaskMarker.NamedPlay(request, reply) is not null;
        if (media is not null && !namedSong && TaskMarker.Media(reply) is { Count: > 0 } commands && await MediaAsync(media, commands, player, ct) is { } played)
            results.Add(played);
        return results.Count == 0 ? null : new(string.Join(' ', results.Select(r => r.Say)), string.Join('\n', results.Select(r => r.Note)));
    }

    /// <summary>Plays, pauses, skips or changes the volume; says what's playing afterwards. Null when there's nothing to add.</summary>
    /// <param name="opened">An app this reply just opened ("Spotify"): it gets a few seconds to start before "play" reaches it.</param>
    private async Task<(string Say, string Note)?> MediaAsync(IMediaControl player, IReadOnlyList<MediaCommand> commands, string? opened, CancellationToken ct)
    {
        if (opened is not null)
        {
            for (var waited = TimeSpan.Zero; waited < PlayerStartLimit; waited += Poll)
            {
                if (await player.NowPlayingAsync(opened, ct) is { } now && now.App.Contains(opened, StringComparison.OrdinalIgnoreCase)) break;
                await Task.Delay(Poll, time, ct);
            }
        }
        var sent = true;
        foreach (var command in commands) sent &= await player.SendAsync(command, opened, ct);
        var last = commands[^1];
        if (last is MediaCommand.VolumeUp or MediaCommand.VolumeDown or MediaCommand.Mute) return null;
        if (last == MediaCommand.Pause) return sent ? null : ("Nothing is playing right now.", "Nothing was playing to pause.");
        await Task.Delay(TimeSpan.FromMilliseconds(900), time, ct); // the player takes a moment to report the new song
        if (await player.NowPlayingAsync(opened, ct) is { Playing: true } playing)
            return ($"Playing {playing.Describe()}.", $"Now playing: {playing.Describe()} (in {playing.App}).");
        LogNothingToPlay(logger);
        const string Nothing = "There's nothing to resume there. Tell me a song, artist or playlist and I'll put it on.";
        return (Nothing, Nothing);
    }

    private async Task<(string Say, string Note)> FindAsync(FileQuery query, CancellationToken ct, string? notFound = null)
    {
        IReadOnlyList<FoundFile> files;
        try { files = await computer.FindFilesAsync(query, ct); }
        catch (ComputerActionException) { files = []; }
        LogFound(logger, files.Count);
        if (files.Count == 0)
        {
            var none = notFound ?? $"I couldn't find {KindName(query.Kind)} matching \"{query.Words}\" on this PC.";
            return (none, none);
        }
        var words = query.Words.Split(' ');
        // "My resume" next to a friend's: a file named with every word and the user's own name is theirs.
        if (settings.Current.UserName?.Split(' ')[0] is { Length: >= 3 } me)
            files = [.. files.OrderByDescending(f => Name(f.Path).Contains(me, StringComparison.OrdinalIgnoreCase)
                && words.All(w => Name(f.Path).Contains(w, StringComparison.OrdinalIgnoreCase)))];
        var list = string.Join('\n', files.Take(MaxListed).Select((f, i) => $"{i + 1}. {f.Path} (changed {Ago(f.Modified)})"));
        // Only the text mentions the words, and in more than one file: that's a guess, so ask instead of opening one.
        if (files.Count > 1 && !words.Any(w => Name(files[0].Path).Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            var options = files.Take(3).Select(f => $"\"{Stem(f.Path)}\"").ToList();
            var ask = $"No file is named like that, but {string.Join(", ", options.SkipLast(1))} and {options[^1]} mention it. Which one should I open?";
            return (ask, $"{ask}\nFiles that mention \"{query.Words}\" (none opened):\n{list}");
        }
        var best = files[0];
        string say;
        try
        {
            await computer.OpenAsync(best.Path, ct);
            say = $"Opening \"{Stem(best.Path)}\" from {Folder(best.Path)}, last changed {Ago(best.Modified)}.";
        }
        catch (ComputerActionException)
        {
            say = $"I found \"{Stem(best.Path)}\" in {Folder(best.Path)}, but it wouldn't open.";
        }
        if (files.Count > 1) say += $" There {(files.Count == 2 ? "is 1 more match" : $"are {files.Count - 1} more matches")} if it's not the right one.";
        return (say, $"{say}\nFiles found for \"{query.Words}\", best first (the first was opened):\n{list}");
    }

    /// <summary>Spoken-friendly age: "today", "yesterday", "3 days ago", "2 weeks ago", "in March", "in 2024".</summary>
    internal string Ago(DateTimeOffset modified)
    {
        var now = time.GetLocalNow();
        var then = modified.ToOffset(now.Offset);
        var days = (now.Date - then.Date).Days;
        return days switch
        {
            <= 0 => "today",
            1 => "yesterday",
            < 7 => $"{days} days ago",
            < 28 => days < 14 ? "last week" : $"{days / 7} weeks ago",
            _ => then.Year == now.Year ? "in " + then.ToString("MMMM", CultureInfo.InvariantCulture) : $"in {then.Year}"
        };
    }

    // Core is platform-neutral, so Windows paths are split by hand.
    private static string Name(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    private static string Stem(string path) => Name(path) is var n && n.LastIndexOf('.') is > 0 and var dot ? n[..dot] : Name(path);

    private static string Folder(string path)
    {
        var end = path.LastIndexOfAny(['\\', '/']);
        return end <= 0 ? "your PC" : Name(path[..end]);
    }

    private static string KindName(FileKind kind) => kind switch
    {
        FileKind.Any => "a file",
        FileKind.Pdf => "a PDF",
        FileKind.Image => "an image",
        FileKind.Audio => "an audio file",
        FileKind.Archive => "an archive",
        _ => "a " + kind.ToString().ToLowerInvariant()
    };

    /// <summary>"Open the last COA PDF.", "can you please open spotify for me", "hey glint, launch word".</summary>
    [GeneratedRegex(@"^(?:(?:hey\s+)?glint[,\s]+)?(?:(?:please|can you|could you|would you|just)[,\s]+)*(?:open|launch)\s+(?:up\s+)?(?<what>[^\n?]+?)(?:\s+for me)?(?:\s+please)?[.!\s]*$", RegexOptions.IgnoreCase)]
    private static partial Regex OpenRequest();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reply said it was opening something but had no marker; using the request")]
    private static partial void LogMarkerMissing(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't open something a reply asked for")]
    private static partial void LogOpenFailed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Asked to play, but nothing is playing afterwards")]
    private static partial void LogNothingToPlay(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "File search found {Count} files")]
    private static partial void LogFound(ILogger logger, int count);
}
