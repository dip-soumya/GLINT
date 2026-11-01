using System.Text;

namespace GLINT.Presentation.Markdown;

/// <summary>
/// Small, forgiving CommonMark subset for chat replies: headings, paragraphs, bullet/numbered lists,
/// quotes, fenced code, tables (as monospace), rules, and inline bold/italic/strike/code/links.
/// Single pass over lines; tolerant of half-streamed input (unclosed fences/markers render sensibly).
/// </summary>
public static class MarkdownParser
{
    private static readonly IReadOnlyList<MdInline> NoInlines = [];

    public static IReadOnlyList<MdBlock> Parse(string? markdown)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrEmpty(markdown)) return blocks;

        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var para = new StringBuilder();
        var paraSource = new StringBuilder();

        void FlushParagraph()
        {
            if (para.Length == 0) return;
            blocks.Add(new MdBlock(MdBlockKind.Paragraph, paraSource.ToString(), ParseInlines(para.ToString())));
            para.Clear();
            paraSource.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            var indent = line.Length - trimmed.Length;

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                FlushParagraph();
                var fence = trimmed[..3];
                var lang = trimmed[3..].Trim();
                var code = new StringBuilder();
                var src = new StringBuilder(line);
                var j = i + 1;
                for (; j < lines.Length && !lines[j].TrimStart().StartsWith(fence, StringComparison.Ordinal); j++)
                {
                    if (code.Length > 0) code.Append('\n');
                    code.Append(lines[j]);
                    src.Append('\n').Append(lines[j]);
                }
                if (j < lines.Length) src.Append('\n').Append(lines[j]);
                blocks.Add(new MdBlock(MdBlockKind.CodeBlock, src.ToString(), NoInlines,
                    Language: lang.Length == 0 ? null : lang, Code: code.ToString()));
                i = j;
                continue;
            }

            if (trimmed.Length == 0) { FlushParagraph(); continue; }

            if (IsRule(trimmed)) { FlushParagraph(); blocks.Add(new MdBlock(MdBlockKind.Rule, line, NoInlines)); continue; }

            var hashes = CountLeading(trimmed, '#');
            if (hashes is >= 1 and <= 6 && trimmed.Length > hashes && trimmed[hashes] == ' ')
            {
                FlushParagraph();
                blocks.Add(new MdBlock(MdBlockKind.Heading, line, ParseInlines(trimmed[(hashes + 1)..].Trim().TrimEnd('#').TrimEnd()), Level: hashes));
                continue;
            }

            if (trimmed.Length > 1 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ')
            {
                FlushParagraph();
                blocks.Add(new MdBlock(MdBlockKind.BulletItem, line, ParseInlines(trimmed[2..].Trim()), Indent: indent / 2));
                continue;
            }

            if (TryNumbered(trimmed, out var number, out var rest))
            {
                FlushParagraph();
                blocks.Add(new MdBlock(MdBlockKind.NumberedItem, line, ParseInlines(rest), Indent: indent / 2, Number: number));
                continue;
            }

            if (trimmed[0] == '>')
            {
                FlushParagraph();
                var q = new StringBuilder();
                var src = new StringBuilder();
                for (; i < lines.Length && lines[i].TrimStart() is { Length: > 0 } t && t[0] == '>'; i++)
                {
                    if (q.Length > 0) { q.Append('\n'); src.Append('\n'); }
                    q.Append(t.AsSpan(1).TrimStart());
                    src.Append(lines[i]);
                }
                i--;
                blocks.Add(new MdBlock(MdBlockKind.Quote, src.ToString(), ParseInlines(q.ToString())));
                continue;
            }

            if (trimmed[0] == '|')
            {
                FlushParagraph();
                var rows = new List<string>();
                var src = new StringBuilder();
                for (; i < lines.Length && lines[i].TrimStart() is { Length: > 0 } t && t[0] == '|'; i++)
                {
                    if (src.Length > 0) src.Append('\n');
                    src.Append(lines[i]);
                    rows.Add(t.Trim());
                }
                i--;
                blocks.Add(new MdBlock(MdBlockKind.Table, src.ToString(), NoInlines, Code: FormatTable(rows)));
                continue;
            }

            if (para.Length > 0) { para.Append('\n'); paraSource.Append('\n'); }
            para.Append(trimmed);
            paraSource.Append(line);
        }
        FlushParagraph();
        return blocks;
    }

    /// <summary>Inline pass: O(n) per text. Openers are only honoured if a matching closer exists later.</summary>
    public static IReadOnlyList<MdInline> ParseInlines(string text)
    {
        var result = new List<MdInline>();
        var sb = new StringBuilder();
        var style = MdStyle.None;
        var closers = new ClosingIndex(text);

        void Flush()
        {
            if (sb.Length == 0) return;
            result.Add(new MdInline(sb.ToString(), style));
            sb.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1])) { sb.Append(text[++i]); continue; }

            if (c == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    result.Add(new MdInline(text[(i + 1)..end], style | MdStyle.Code));
                    i = end;
                    continue;
                }
            }

            if (c == '[' && TryLink(text, i, out var label, out var uri, out var consumed))
            {
                Flush();
                foreach (var part in ParseInlines(label)) result.Add(part with { Style = part.Style | style, Link = uri });
                i += consumed - 1;
                continue;
            }

            if ((c == '*' || c == '_' || c == '~') && i + 1 < text.Length && text[i + 1] == c)
            {
                var flag = c == '~' ? MdStyle.Strike : MdStyle.Bold;
                if ((style & flag) != 0 || closers.HasDouble(c, i + 2))
                {
                    Flush();
                    style ^= flag;
                    i++;
                    continue;
                }
            }
            else if (c == '*' || (c == '_' && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))))
            {
                // Single '*' toggles italic; single '_' only at word starts/ends so snake_case stays intact.
                var closing = (style & MdStyle.Italic) != 0;
                var valid = closing
                    ? i > 0 && text[i - 1] != ' '
                    : i + 1 < text.Length && text[i + 1] != ' ' && closers.HasSingle(c, i + 1);
                if (valid)
                {
                    Flush();
                    style ^= MdStyle.Italic;
                    continue;
                }
            }
            sb.Append(c);
        }
        Flush();
        return result;
    }

    private static bool TryLink(string text, int start, out string label, out Uri? uri, out int consumed)
    {
        (label, uri, consumed) = ("", null, 0);
        var close = text.IndexOf("](", start + 1, StringComparison.Ordinal);
        if (close < 0) return false;
        var end = text.IndexOf(')', close + 2);
        if (end < 0) return false;
        // Only absolute web links are clickable; anything else (file:, javascript:, relative) stays plain text.
        if (!Uri.TryCreate(text[(close + 2)..end].Trim(), UriKind.Absolute, out var u) ||
            (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return false;
        (label, uri, consumed) = (text[(start + 1)..close], u, end - start + 1);
        return true;
    }

    private static string FormatTable(List<string> rows)
    {
        var cells = new List<string[]>(rows.Count);
        foreach (var r in rows)
        {
            var parts = r.Trim('|').Split('|').Select(p => p.Trim()).ToArray();
            if (parts.All(p => p.Length > 0 && p.All(ch => ch is '-' or ':'))) continue; // alignment row
            cells.Add(parts);
        }
        var cols = cells.Count == 0 ? 0 : cells.Max(r => r.Length);
        var widths = new int[cols];
        foreach (var r in cells) for (var c = 0; c < r.Length; c++) widths[c] = Math.Max(widths[c], r[c].Length);
        var sb = new StringBuilder();
        for (var r = 0; r < cells.Count; r++)
        {
            if (r > 0) sb.Append('\n');
            for (var c = 0; c < cols; c++)
            {
                if (c > 0) sb.Append("  │  ");
                sb.Append((c < cells[r].Length ? cells[r][c] : "").PadRight(widths[c]));
            }
            if (r == 0 && cells.Count > 1) sb.Append('\n').Append(string.Join("──┼──", widths.Select(w => new string('─', w))));
        }
        return sb.ToString();
    }

    private static bool TryNumbered(string s, out int number, out string rest)
    {
        (number, rest) = (0, "");
        var d = 0;
        while (d < s.Length && d < 9 && char.IsAsciiDigit(s[d])) d++;
        if (d == 0 || d + 1 >= s.Length || s[d] is not ('.' or ')') || s[d + 1] != ' ') return false;
        number = int.Parse(s.AsSpan(0, d), System.Globalization.CultureInfo.InvariantCulture);
        rest = s[(d + 2)..].Trim();
        return true;
    }

    private static bool IsRule(string s)
    {
        if (s.Length < 3 || s[0] is not ('-' or '*' or '_')) return false;
        var count = 0;
        foreach (var ch in s)
        {
            if (ch == s[0]) count++;
            else if (ch != ' ') return false;
        }
        return count >= 3;
    }

    private static int CountLeading(string s, char c)
    {
        var n = 0;
        while (n < s.Length && s[n] == c) n++;
        return n;
    }

    private static bool IsEscapable(char c) => c is '\\' or '`' or '*' or '_' or '~' or '[' or ']' or '(' or ')' or '#' or '|' or '>';

    /// <summary>
    /// Precomputed "last position" of each marker so "is there a closer after i?" is O(1) instead of a scan.
    /// </summary>
    private readonly struct ClosingIndex
    {
        private readonly int _lastStar, _lastUnderscore, _lastDoubleStar, _lastDoubleUnderscore, _lastDoubleTilde;

        public ClosingIndex(string t)
        {
            _lastStar = t.LastIndexOf('*');
            _lastUnderscore = t.LastIndexOf('_');
            _lastDoubleStar = t.LastIndexOf("**", StringComparison.Ordinal);
            _lastDoubleUnderscore = t.LastIndexOf("__", StringComparison.Ordinal);
            _lastDoubleTilde = t.LastIndexOf("~~", StringComparison.Ordinal);
        }

        public bool HasDouble(char c, int from) => (c switch { '*' => _lastDoubleStar, '_' => _lastDoubleUnderscore, _ => _lastDoubleTilde }) >= from;
        public bool HasSingle(char c, int from) => (c == '*' ? _lastStar : _lastUnderscore) >= from;
    }
}
