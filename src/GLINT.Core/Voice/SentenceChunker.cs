using System.Text;
using System.Text.RegularExpressions;

namespace GLINT.Core.Voice;

/// <summary>
/// Turns a stream of text deltas into speakable sentences, so speech can start before the reply finishes.
/// A boundary is . ! ? … followed by whitespace (so "3.5" and "e.g" mid-token don't split), or a line break,
/// never inside a [[marker]].
/// </summary>
public sealed partial class SentenceChunker
{
    private readonly StringBuilder _buffer = new();

    public IReadOnlyList<string> Append(string delta)
    {
        _buffer.Append(delta);
        List<string>? ready = null;
        var start = 0;
        for (var i = 0; i < _buffer.Length; i++)
        {
            var c = _buffer[i];
            if (c == '[' && i + 1 < _buffer.Length && _buffer[i + 1] == '[')
            {
                // A marker ([[point:…]], [[do:…]]) may hold sentences of its own; never cut inside one.
                if (MarkerEnd(i) is not { } end) break;
                i = end;
                continue;
            }
            var boundary = c == '\n' || (c is '.' or '!' or '?' or '…' && i + 1 < _buffer.Length
                && char.IsWhiteSpace(_buffer[i + 1]) && !IsListNumber(start, i));
            if (!boundary) continue;
            Add(ref ready, _buffer.ToString(start, i + 1 - start));
            start = i + 1;
        }
        _buffer.Remove(0, start);
        return ready ?? (IReadOnlyList<string>)[];
    }

    /// <summary>Index of the last ']' closing the marker that opens at <paramref name="open"/> (markers may nest); null until it arrives.</summary>
    private int? MarkerEnd(int open)
    {
        var depth = 0;
        for (var j = open; j + 1 < _buffer.Length; j++)
        {
            if (_buffer[j] == '[' && _buffer[j + 1] == '[') { depth++; j++; }
            else if (_buffer[j] == ']' && _buffer[j + 1] == ']')
            {
                if (--depth == 0) return j + 1;
                j++;
            }
        }
        return null;
    }

    /// <summary>"1." at the start of a chunk is a list marker, not a sentence.</summary>
    private bool IsListNumber(int start, int dot)
    {
        var digits = 0;
        for (var j = start; j < dot; j++)
        {
            if (char.IsAsciiDigit(_buffer[j])) digits++;
            else if (!char.IsWhiteSpace(_buffer[j])) return false;
        }
        return digits > 0;
    }

    /// <summary>Returns whatever is left once the stream has ended.</summary>
    public string? Flush()
    {
        var rest = ForSpeech(_buffer.ToString());
        _buffer.Clear();
        return rest.Length == 0 ? null : rest;
    }

    private static void Add(ref List<string>? list, string raw)
    {
        var text = ForSpeech(raw);
        if (text.Length > 0) (list ??= []).Add(text);
    }

    /// <summary>Strips Markdown the model may emit anyway, so the voice doesn't read out symbols.</summary>
    internal static string ForSpeech(string text)
    {
        text = PointMarkers.Strip(text);
        text = MarkdownLink().Replace(text, "$1");
        text = LinePrefix().Replace(text, "");
        text = Symbols().Replace(text, "");
        return Whitespace().Replace(text, " ").Trim();
    }

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();
    [GeneratedRegex(@"^\s*(#{1,6}\s+|[-*+]\s+|>\s*|\d+\.\s+)", RegexOptions.Multiline)]
    private static partial Regex LinePrefix();
    [GeneratedRegex(@"[*_`~#|]")]
    private static partial Regex Symbols();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
