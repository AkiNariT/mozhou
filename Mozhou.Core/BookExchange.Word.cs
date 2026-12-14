using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Mozhou.Core;

public static partial class BookExchange
{
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Dublin = "http://purl.org/dc/elements/1.1/";

    private static void ReadWord(Dictionary<string, ZipArchiveEntry> parts, NovelProject book)
    {
        var document = ReadXml(parts, "word/document.xml");
        XNamespace w = document.Name.Namespace;
        var body = document.Element(w + "body") ?? throw new InvalidDataException("Word 文档缺少正文。");
        if (parts.ContainsKey("docProps/core.xml") &&
            ReadXml(parts, "docProps/core.xml").Element(Dublin + "title")?.Value is { Length: > 0 } title) book.Title = title;
        string? Val(XElement? parent, string tag) => (string?)parent?.Element(w + tag)?.Attribute(w + "val");
        static int Heading(string? name) => name?.Replace(" ", "").ToLowerInvariant() switch
        {
            "heading1" or "标题1" => 1,
            "heading2" or "标题2" => 2,
            "title" or "标题" => 3,
            "mozhouvolume" => -1,
            _ => 0
        };
        int Level(XElement? properties, string? name) => Val(properties, "outlineLvl") switch
        {
            "0" => 1, "1" => 2, _ => Heading(name)
        };
        var styles = new Dictionary<string, int>();
        if (parts.ContainsKey("word/styles.xml"))
            foreach (var style in ReadXml(parts, "word/styles.xml").Elements(w + "style"))
            {
                if ((string?)style.Attribute(w + "styleId") is not string key) continue;
                int level = Level(style.Element(w + "pPr"), Val(style, "name"));
                styles[key] = key == "MozhouVolume" ? -1 : level != 0 ? level : Heading(key);
            }

        var lines = new List<Paragraph>();
        foreach (var p in body.Descendants(w + "p"))
        {
            if (p.Ancestors(w + "del").Any() || p.Ancestors(w + "p").Any()) continue;
            var properties = p.Element(w + "pPr");
            string id = Val(properties, "pStyle") ?? "";
            int level = Level(properties, id);
            if (level == 0) level = styles.GetValueOrDefault(id);
            var text = new StringBuilder();
            foreach (var run in p.Descendants())
            {
                if (run.Name.Namespace != w || run.Ancestors(w + "del").Any()) continue;
                switch (run.Name.LocalName)
                {
                    case "t": text.Append(run.Value); break;
                    // Paragraph settings also contain w:tab elements for tab stops.
                    case "tab" when run.Parent?.Name == w + "r": text.Append('\t'); break;
                    case "br": case "cr": text.Append("\r\n"); break;
                    case "noBreakHyphen": text.Append('\u2011'); break;
                }
            }
            string value = text.ToString();
            if (level == 3 && lines.Count == 0 && !string.IsNullOrWhiteSpace(value)) { book.Title = value; continue; }
            lines.Add(new(value, level == 3 ? 0 : level));
        }
        AppendChapters(book, lines, lines.Any(l => l.Level != 0) ? "序言" : book.Title);
    }

    internal static void WriteWord(ZipArchive zip, string title, List<NovelEntry> chapters)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        XElement Type(string part, string type) => new(ct + "Override", new XAttribute("PartName", part), new XAttribute("ContentType", "application/vnd." + type + "+xml"));
        XElement Link(string id, string relation, string file) => new(rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", relation), new XAttribute("Target", file));
        WriteXml(zip, "[Content_Types].xml", new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Type("/word/document.xml", "openxmlformats-officedocument.wordprocessingml.document.main"),
            Type("/word/styles.xml", "openxmlformats-officedocument.wordprocessingml.styles"),
            Type("/docProps/core.xml", "openxmlformats-package.core-properties")));
        WriteXml(zip, "_rels/.rels", new XElement(rel + "Relationships",
            Link("rId1", Office + "/officeDocument", "word/document.xml"),
            Link("rId2", rel.NamespaceName + "/metadata/core-properties", "docProps/core.xml")));
        WriteXml(zip, "word/_rels/document.xml.rels", new XElement(rel + "Relationships", Link("rId1", Office + "/styles", "styles.xml")));
        WriteXml(zip, "docProps/core.xml", new XElement(cp + "coreProperties", new XAttribute(XNamespace.Xmlns + "dc", Dublin), new XElement(Dublin + "title", title)));
        XElement Val(string tag, object value) => new(w + tag, new XAttribute(w + "val", value));
        XElement Heading(string id, string name, int outline) => new(w + "style",
            new XAttribute(w + "type", "paragraph"), new XAttribute(w + "styleId", id), Val("name", name), Val("basedOn", "Normal"), Val("next", "Normal"),
            new XElement(w + "qFormat"), new XElement(w + "pPr", new XElement(w + "keepNext"), Val("outlineLvl", outline)),
            new XElement(w + "rPr", new XElement(w + "b"), Val("sz", outline == 0 ? 36 : 30)));
        WriteXml(zip, "word/styles.xml", new XElement(w + "styles", new XAttribute(XNamespace.Xmlns + "w", w),
            new XElement(w + "style", new XAttribute(w + "type", "paragraph"), new XAttribute(w + "styleId", "Normal"), new XAttribute(w + "default", "1"), Val("name", "Normal")),
            Heading("MozhouVolume", "墨舟分卷", 0), Heading("Heading2", "heading 2", 1)));

        XElement Text(string value) => new(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value);
        XElement ParagraphElement(string value, string? style = null)
        {
            var run = new XElement(w + "r");
            var chunks = value.Split('\t');
            for (int i = 0; i < chunks.Length; i++)
            {
                if (i != 0) run.Add(new XElement(w + "tab"));
                run.Add(Text(chunks[i]));
            }
            return new XElement(w + "p", style == null ? null : new XElement(w + "pPr", Val("pStyle", style)), run);
        }
        var body = new XElement(w + "body");
        string group = "";
        foreach (var chapter in chapters)
        {
            if (group != chapter.Group) body.Add(ParagraphElement(group = chapter.Group, "MozhouVolume"));
            body.Add(ParagraphElement(chapter.Title, "Heading2"));
            foreach (string line in Lines(chapter.Content)) body.Add(ParagraphElement(line));
        }
        WriteXml(zip, "word/document.xml", new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w), body));
    }
}
