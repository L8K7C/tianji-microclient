using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Tianji.Core.Combat;

internal sealed record BattleReportSnapshot(IReadOnlyList<(int Round, string Text)> Lines, bool Finished)
{
    internal static BattleReportSnapshot? Capture(BattleBroadcast source, int? expectedGeneration = null)
    {
        if (source.CaptureExport(expectedGeneration) is not { } archive) return null;
        var rows = new List<(int Round, string Text)>(archive.Rows.Length);
        foreach (var (round, original) in archive.Rows)
        {
            if (round > 0 && original == $"===Round:{round}===") continue;
            string prefix = $"[Round-{round}] ";
            string line = round > 0 && original.StartsWith(prefix, StringComparison.Ordinal) ? original[prefix.Length..] : original;
            rows.Add((round, line));
        }
        return new(rows, archive.Finished);
    }
}

internal static class BattleReportWord
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string RelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string BodyStyle = "Normal", TitleStyle = "ReportTitle", MetaStyle = "ReportMeta", RoundStyle = "ReportRound";

    internal static void Write(Stream destination, BattleReportSnapshot source)
    {
        if (source.Lines.Count == 0) throw new ArgumentException("当前没有可以导出的战斗播报。");

        int lastRound = source.Lines.Max(line => line.Round);
        string scope = source.Finished ? "对局已结束" : "记录截至本次导出";
        string status = $"战斗播报 · {scope}";
        var body = new XElement(W + "body",
            Paragraph("战斗播报", TitleStyle),
            Paragraph(lastRound > 0 ? $"{status} · 至第 {lastRound} 回合" : status, MetaStyle));
        int previous = 0;
        foreach (var line in source.Lines)
        {
            if (line.Round > 0 && line.Round != previous)
                body.Add(Paragraph($"第 {line.Round} 回合", RoundStyle));
            previous = line.Round;
            body.Add(Paragraph(line.Text));
        }
        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)),
            new XElement(W + "pgMar", new XAttribute(W + "top", 1000), new XAttribute(W + "bottom", 1000),
                new XAttribute(W + "left", 1080), new XAttribute(W + "right", 1080), new XAttribute(W + "header", 500),
                new XAttribute(W + "footer", 500), new XAttribute(W + "gutter", 0))));
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        WriteXml(zip, "[Content_Types].xml", new XElement(Types + "Types",
            new XElement(Types + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Types + "Override", new XAttribute("PartName", "/word/document.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
            new XElement(Types + "Override", new XAttribute("PartName", "/word/styles.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"))));
        WriteXml(zip, "_rels/.rels", Relationship("officeDocument", "word/document.xml"));
        WriteXml(zip, "word/_rels/document.xml.rels", Relationship("styles", "styles.xml"));
        WriteXml(zip, "word/styles.xml", new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
            Style(BodyStyle, "正文", 22, "202731", before: 0, after: 95),
            Style(TitleStyle, "播报标题", 44, "172333", before: 0, after: 150, bold: true),
            Style(MetaStyle, "对局信息", 20, "525C69", before: 0, after: 180, keepNext: true),
            Style(RoundStyle, "回合标题", 26, "244168", before: 140, after: 65, bold: true, outline: 1)));
        WriteXml(zip, "word/document.xml", new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), body));
    }

    private static XElement Relationship(string type, string target) => new(Relationships + "Relationships",
        new XElement(Relationships + "Relationship", new XAttribute("Id", "rId1"),
            new XAttribute("Type", RelationshipType + type), new XAttribute("Target", target)));

    private static XElement Style(string id, string name, int size, string color, int before, int after,
        bool bold = false, bool keepNext = false, int? outline = null)
    {
        bool normal = id == BodyStyle;
        return new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id),
            normal ? new XAttribute(W + "default", 1) : null,
            new XElement(W + "name", new XAttribute(W + "val", name)),
            normal ? null : new XElement(W + "basedOn", new XAttribute(W + "val", BodyStyle)),
            new XElement(W + "qFormat"),
            new XElement(W + "pPr",
                bold || keepNext ? new XElement(W + "keepNext") : null,
                new XElement(W + "widowControl"),
                new XElement(W + "spacing", new XAttribute(W + "before", before), new XAttribute(W + "after", after),
                    new XAttribute(W + "line", 300), new XAttribute(W + "lineRule", "auto")),
                outline is int level ? new XElement(W + "outlineLvl", new XAttribute(W + "val", level)) : null),
            new XElement(W + "rPr",
                new XElement(W + "rFonts", new XAttribute(W + "ascii", "Calibri"), new XAttribute(W + "hAnsi", "Calibri"),
                    new XAttribute(W + "eastAsia", "Microsoft YaHei")),
                bold ? new XElement(W + "b") : null,
                new XElement(W + "color", new XAttribute(W + "val", color)),
                new XElement(W + "sz", new XAttribute(W + "val", size)),
                new XElement(W + "szCs", new XAttribute(W + "val", size)),
                new XElement(W + "lang", new XAttribute(W + "eastAsia", "zh-CN"))));
    }

    private static XElement Paragraph(string text, string style = BodyStyle)
    {
        var paragraph = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", style))));
        foreach (var (line, index) in text.ReplaceLineEndings("\n").Split('\n').Select((line, index) => (line, index)))
        {
            if (index > 0) paragraph.Add(new XElement(W + "r", new XElement(W + "br")));
            int offset = 0;
            foreach (var (start, length) in BattleBroadcast.StatusHighlights(line))
            {
                if (start > offset) paragraph.Add(TextRun(line[offset..start]));
                paragraph.Add(TextRun(line.Substring(start, length), red: true));
                offset = start + length;
            }
            if (offset < line.Length || line.Length == 0) paragraph.Add(TextRun(line[offset..]));
        }
        return paragraph;
    }

    private static XElement TextRun(string text, bool red = false) => new(W + "r",
        red ? new XElement(W + "rPr", new XElement(W + "color", new XAttribute(W + "val", "D02A2A"))) : null,
        new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"),
            Regex.Replace(text, @"[^\u0009\u0020-\uD7FF\uE000-\uFFFD]|[\uD800-\uDBFF][\uDC00-\uDFFF]", match =>
                match.Length == 2 ? match.Value : "�")));

    private static void WriteXml(ZipArchive zip, string path, XElement element)
    {
        using var stream = zip.CreateEntry(path).Open();
        using var writer = XmlWriter.Create(stream);
        element.Save(writer);
    }
}
