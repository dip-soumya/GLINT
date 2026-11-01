namespace GLINT.Presentation.Markdown;

public enum MdBlockKind { Paragraph, Heading, CodeBlock, BulletItem, NumberedItem, Quote, Table, Rule }

[Flags]
public enum MdStyle { None = 0, Bold = 1, Italic = 2, Code = 4, Strike = 8 }

/// <summary>A styled run of text. <see cref="Link"/> is only ever an absolute http(s) URI.</summary>
public sealed record MdInline(string Text, MdStyle Style = MdStyle.None, Uri? Link = null);

/// <summary>
/// One rendered block. <see cref="Source"/> is the raw markdown it came from: renderers compare it to
/// reuse UI elements for unchanged blocks, so a streaming update only rebuilds the block that grew.
/// </summary>
public sealed record MdBlock(
    MdBlockKind Kind,
    string Source,
    IReadOnlyList<MdInline> Inlines,
    int Level = 0,
    int Indent = 0,
    int Number = 0,
    string? Language = null,
    string? Code = null);
