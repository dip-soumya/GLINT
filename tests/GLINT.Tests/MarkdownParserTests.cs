using GLINT.Presentation.Markdown;

namespace GLINT.Tests;

public sealed class MarkdownParserTests
{
    private static string Flat(IReadOnlyList<MdInline> inlines) => string.Concat(inlines.Select(i => i.Text));

    [Fact]
    public void Parses_block_structure()
    {
        var md = """
            # Title
            Intro line one
            line two

            - bullet *a*
              - nested
            2. second

            > quoted
            > more
            ---
            ```csharp
            var x = 1;
            ```
            """;

        var b = MarkdownParser.Parse(md);

        Assert.Equal([MdBlockKind.Heading, MdBlockKind.Paragraph, MdBlockKind.BulletItem, MdBlockKind.BulletItem,
            MdBlockKind.NumberedItem, MdBlockKind.Quote, MdBlockKind.Rule, MdBlockKind.CodeBlock], b.Select(x => x.Kind));
        Assert.Equal((1, "Title"), (b[0].Level, Flat(b[0].Inlines)));
        Assert.Equal("Intro line one\nline two", Flat(b[1].Inlines));
        Assert.Equal(1, b[3].Indent);
        Assert.Equal(2, b[4].Number);
        Assert.Equal("quoted\nmore", Flat(b[5].Inlines));
        Assert.Equal(("csharp", "var x = 1;"), (b[7].Language, b[7].Code));
    }

    [Fact]
    public void Unclosed_fence_while_streaming_is_still_code()
    {
        var b = MarkdownParser.Parse("Here:\n```py\nprint(1)\nprint(2");
        Assert.Equal(MdBlockKind.CodeBlock, b[^1].Kind);
        Assert.Equal("print(1)\nprint(2", b[^1].Code);
    }

    [Fact]
    public void Inline_styles_are_applied()
    {
        var i = MarkdownParser.ParseInlines("a **bold** *it* `code` ~~gone~~ z");
        Assert.Contains(i, x => x is { Text: "bold", Style: MdStyle.Bold });
        Assert.Contains(i, x => x is { Text: "it", Style: MdStyle.Italic });
        Assert.Contains(i, x => x is { Text: "code", Style: MdStyle.Code });
        Assert.Contains(i, x => x is { Text: "gone", Style: MdStyle.Strike });
        Assert.Equal("a bold it code gone z", Flat(i));
    }

    [Theory]
    [InlineData("2 * 3 = 6")]
    [InlineData("use snake_case_names here")]
    [InlineData("**unclosed bold")]
    [InlineData(@"literal \*stars\*")]
    public void Unmatched_or_escaped_markers_stay_plain(string text)
    {
        var i = MarkdownParser.ParseInlines(text);
        Assert.All(i, x => Assert.Equal(MdStyle.None, x.Style));
        Assert.Equal(text.Replace("\\", "", StringComparison.Ordinal), Flat(i));
    }

    [Fact]
    public void Only_http_links_become_clickable()
    {
        var ok = MarkdownParser.ParseInlines("see [docs](https://learn.microsoft.com) now");
        Assert.Equal(new Uri("https://learn.microsoft.com"), ok.Single(x => x.Text == "docs").Link);

        var bad = MarkdownParser.ParseInlines("[run](file:///c:/windows/system32/calc.exe)");
        Assert.All(bad, x => Assert.Null(x.Link));
    }

    [Fact]
    public void Tables_are_aligned_as_monospace()
    {
        var b = MarkdownParser.Parse("| a | bb |\n|---|---|\n| ccc | d |").Single();
        Assert.Equal(MdBlockKind.Table, b.Kind);
        var lines = b.Code!.Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Equal(lines[0].IndexOf('│', StringComparison.Ordinal), lines[2].IndexOf('│', StringComparison.Ordinal));
    }

    [Fact]
    public void Sources_are_stable_for_unchanged_blocks_while_streaming()
    {
        var before = MarkdownParser.Parse("# H\n\nfirst para\n\nsecond");
        var after = MarkdownParser.Parse("# H\n\nfirst para\n\nsecond grows");
        Assert.Equal(before[0].Source, after[0].Source);
        Assert.Equal(before[1].Source, after[1].Source);
        Assert.NotEqual(before[2].Source, after[2].Source);
    }

    [Fact]
    public void Empty_input_yields_no_blocks() => Assert.Empty(MarkdownParser.Parse(""));
}
