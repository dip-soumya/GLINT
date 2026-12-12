using System.IO.Compression;
using System.Security;
using System.Text;
using System.Xml;

namespace GLINT.Infrastructure.Windows.Control;

/// <summary>
/// Minimal .docx reading and writing without Office or extra packages. Writing understands a little Markdown:
/// "# "/"## "/"### " headings, "- " bullets and **bold**; everything else is a normal paragraph.
/// </summary>
internal static class WordDocument
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static void Write(string path, string content)
    {
        File.Delete(path); // replacing: start clean
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/settings.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"/></Types>
            """);
        Add(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
            """);
        // Without a compatibility setting Word opens the file in "Compatibility Mode" (as if from Word 2007).
        Add(zip, "word/_rels/document.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings" Target="settings.xml"/></Relationships>
            """);
        Add(zip, "word/settings.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:settings xmlns:w="{W}"><w:compat><w:compatSetting w:name="compatibilityMode" w:uri="http://schemas.microsoft.com/office/word" w:val="15"/></w:compat></w:settings>
            """);
        var body = new StringBuilder();
        foreach (var raw in content.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var (size, bold, after) = line.StartsWith("### ", StringComparison.Ordinal) ? (26, true, line[4..])
                : line.StartsWith("## ", StringComparison.Ordinal) ? (30, true, line[3..])
                : line.StartsWith("# ", StringComparison.Ordinal) ? (36, true, line[2..])
                : (22, false, line);
            if (!bold && (after.StartsWith("- ", StringComparison.Ordinal) || after.StartsWith("* ", StringComparison.Ordinal))) after = "•  " + after[2..];
            body.Append("<w:p><w:pPr><w:spacing w:after=\"").Append(bold ? 120 : 160).Append("\"/></w:pPr>");
            // Alternate plain/bold at each ** so inline emphasis survives.
            var pieces = after.Split("**");
            for (var i = 0; i < pieces.Length; i++)
            {
                if (pieces[i].Length == 0) continue;
                body.Append("<w:r><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/>")
                    .Append(bold || i % 2 == 1 ? "<w:b/>" : "").Append("<w:sz w:val=\"").Append(size).Append("\"/></w:rPr><w:t xml:space=\"preserve\">")
                    .Append(SecurityElement.Escape(pieces[i])).Append("</w:t></w:r>");
            }
            body.Append("</w:p>");
        }
        Add(zip, "word/document.xml",
            $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"{W}\"><w:body>{body}<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:body></w:document>");
    }

    /// <summary>The document's text, one line per paragraph.</summary>
    public static string ReadText(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("not a Word document");
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var text = new StringBuilder();
        while (xml.Read())
        {
            if (xml.NamespaceURI != W) continue;
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "t") text.Append(xml.ReadElementContentAsString());
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "tab") text.Append('\t');
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "br") text.Append('\n');
            else if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "p") text.Append('\n');
        }
        return text.ToString().TrimEnd();
    }

    private static void Add(ZipArchive zip, string name, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(xml);
    }
}
