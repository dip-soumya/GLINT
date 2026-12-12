using System.Text.RegularExpressions;

namespace GLINT.Core.Conversations;

/// <summary>
/// Listener mode: the user wants to vent and be heard, not fixed. Switched on and off by what they say, so it works the
/// same by voice and in the chat window. Conversations in this mode are private: they use the local model when one is set.
/// </summary>
public static partial class ListenerMode
{
    public const string PrivateTitle = "🔒 Just talking";

    public static bool IsStartRequest(string text) => Start().IsMatch(Normalise(text));
    public static bool IsStopRequest(string text) => Stop().IsMatch(Normalise(text));

    private static string Normalise(string text) => text.Replace('’', '\'').ToLowerInvariant();

    // "can i just vent", "i really need to rant", "let me vent", "just listen", "i need someone to talk to", "off the record"…
    [GeneratedRegex(@"\b(need|want|wanna|gotta|got to|have to|let me|lemme|can i|could i|may i|mind if i)\b(\s+\w+){0,3}\s+(vent|rant)\b"
        + @"|\b(vent|rant)\s+(session|for a (sec|second|bit|minute|min))\b"
        + @"|\bjust\s+(listen|need (someone|somebody|you) to listen)\b"
        + @"|\b(someone|somebody)\s+to\s+(talk|listen)\b"
        + @"|\b(listener|private) mode\b|\boff the record\b")]
    private static partial Regex Start();

    [GeneratedRegex(@"\bdone (venting|ranting)\b|\b(exit|stop|leave|end|turn off)\s+(the\s+)?(listener|private) mode\b|\bback to normal\b")]
    private static partial Regex Stop();
}
