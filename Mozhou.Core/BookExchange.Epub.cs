using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Mozhou.Core;

public static partial class BookExchange
{
    private static string EpubPath(string origin, string href)
    {
        string relative = Uri.UnescapeDataString(href.Split('#', '?')[0]);
        if (relative.Length is 0 or > 1024 || relative.StartsWith('/') || relative.Contains(':') || relative.Contains('\\'))
            throw new InvalidDataException("不支持外部或无效的 EPUB 引用。");
        var pieces = origin.Split('/').SkipLast(1).ToList();
        foreach (string item in relative.Split('/'))
        {
            if (item is "" or ".") continue;
            if (item != "..") pieces.Add(item);
            else if (pieces.Count > 0) pieces.RemoveAt(pieces.Count - 1);
            else throw new InvalidDataException("EPUB 引用超出了文件范围。");
        }
        return string.Join('/', pieces);
    }

    private static void ReadEpub(Dictionary<string, ZipArchiveEntry> parts, NovelProject book)
    {
        var container = ReadXml(parts, "META-INF/container.xml");
        var path = EpubPath("", (string?)container.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path") ?? "");
        var package = ReadXml(parts, path);
        var ns = package.Name.Namespace;
        var title = package.Element(ns + "metadata")?.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value;
        if (!string.IsNullOrWhiteSpace(title)) book.Title = title;
        var manifest = package.Element(ns + "manifest") ?? throw new InvalidDataException("EPUB 缺少资源清单。");
        var items = manifest.Elements(ns + "item").ToDictionary(e => (string?)e.Attribute("id") ?? "");
        var spine = package.Element(ns + "spine") ?? throw new InvalidDataException("EPUB 缺少阅读顺序。");
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in spine.Elements(ns + "itemref"))
        {
            string id = (string?)reference.Attribute("idref") ?? "";
            if (!items.TryGetValue(id, out var item)) throw new InvalidDataException("EPUB 存在无法定位的章节。");
            bool navigation = item.Attribute("properties")?.Value.Split((char[]?)null).Contains("nav") == true;
            if ((string?)item.Attribute("media-type") is not ("application/xhtml+xml" or "text/html" or null))
                continue;
            string href = EpubPath(path, (string?)item.Attribute("href") ?? "");
            // Tolerate an absent optional navigation resource as in earlier versions.
            if (navigation && !parts.ContainsKey(href)) continue;
            if (!visited.Add(href)) continue;
            var html = ReadXml(parts, href);
            var body = html.Element(html.Name.Namespace + "body") ?? throw new InvalidDataException("EPUB 章节缺少正文，请检查文件是否被加密。");
            string? label = html.Element(html.Name.Namespace + "head")?.Element(html.Name.Namespace + "title")?.Value;
            var lines = new List<Paragraph>();
            int beforeNavigation = -1;
            var buffer = new StringBuilder();
            void Emit(int level, bool empty = false)
            {
                if (empty || buffer.Length > 0) lines.Add(new(buffer.ToString(), level));
                buffer.Clear();
            }
            void Walk(XElement element)
            {
                string tag = element.Name.LocalName.ToLowerInvariant();
                if (tag == "nav")
                {
                    if (beforeNavigation < 0) beforeNavigation = lines.Count;
                    return;
                }
                if (tag is "script" or "style" or "noscript" or "template" || element.Attribute("hidden") != null) return;
                if (tag == "br") { buffer.Append("\r\n"); return; }
                bool block = tag is "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "div" or "section" or "li" or "pre" or "blockquote" or "tr" or "body";
                if (block) Emit(0);
                foreach (var node in element.Nodes())
                {
                    if (node is XElement child) Walk(child);
                    else if (node is XText text)
                    {
                        if (tag is "section" or "div" or "body" or "article" or "ul" or "ol" &&
                            string.IsNullOrWhiteSpace(text.Value) && buffer.Length == 0) continue;
                        buffer.Append(text.Value.ReplaceLineEndings("\r\n"));
                    }
                }
                if (block) Emit(tag == "h1" ? 1 : tag == "h2" ? 2 : 0, tag == "p");
            }
            Walk(body);
            if (navigation)
            {
                // A spine document can contain both a TOC and chapters. Ignore a standalone
                // TOC heading, but keep the heading when the text after the nav belongs to it.
                if (!lines.Any(line => line.Level == 0 && !string.IsNullOrWhiteSpace(line.Text))) continue;
                if (beforeNavigation > 0 && lines[beforeNavigation - 1].Level > 0)
                {
                    var next = lines.Skip(beforeNavigation).FirstOrDefault(line => !string.IsNullOrWhiteSpace(line.Text));
                    // A level-one heading followed by level two is a volume, not a TOC caption.
                    if (next.Level > 0 && next.Level <= lines[beforeNavigation - 1].Level)
                        lines.RemoveAt(beforeNavigation - 1);
                }
            }
            string fallback = string.IsNullOrWhiteSpace(label) ? $"第{book.Entries.Count + 1}章" : label;
            AppendChapters(book, lines, fallback, (string?)body.Attribute("data-mozhou-group") ?? "");
        }
    }

    internal static void WriteEpub(ZipArchive zip, string title, List<NovelEntry> chapters)
    {
        using (var stream = zip.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            stream.Write("application/epub+zip"u8);
        XNamespace ocf = "urn:oasis:names:tc:opendocument:xmlns:container";
        XNamespace opf = "http://www.idpf.org/2007/opf";
        XNamespace h = "http://www.w3.org/1999/xhtml";
        XNamespace epub = "http://www.idpf.org/2007/ops";
        WriteXml(zip, "META-INF/container.xml", new XElement(ocf + "container", new XAttribute("version", "1.0"),
            new XElement(ocf + "rootfiles", new XElement(ocf + "rootfile", new XAttribute("full-path", "EPUB/package.opf"),
                new XAttribute("media-type", "application/oebps-package+xml")))));
        var metadata = new XElement(opf + "metadata", new XAttribute(XNamespace.Xmlns + "dc", Dublin),
            new XElement(Dublin + "identifier", new XAttribute("id", "bookid"), "urn:uuid:" + Guid.NewGuid()),
            new XElement(Dublin + "title", title), new XElement(Dublin + "language", "zh-CN"),
            new XElement(opf + "meta", new XAttribute("property", "dcterms:modified"), DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        XElement Item(string id, string href) => new(opf + "item", new XAttribute("id", id), new XAttribute("href", href), new XAttribute("media-type", "application/xhtml+xml"));
        var navItem = Item("nav", "nav.xhtml");
        navItem.SetAttributeValue("properties", "nav");
        var manifest = new XElement(opf + "manifest", navItem);
        var spine = new XElement(opf + "spine");
        var toc = new XElement(h + "ol");
        var current = toc;
        string volume = "";
        XElement Page(string name, XElement body) => new(h + "html", new XAttribute(XNamespace.Xmlns + "epub", epub), new XAttribute(XNamespace.Xml + "lang", "zh-CN"),
            new XElement(h + "head", new XElement(h + "title", name),
                new XElement(h + "style", "p { white-space: pre-wrap; margin: 0; line-height: 1.8; min-height: 1.8em; }")), body);
        for (int i = 0; i < chapters.Count; ++i)
        {
            var chapter = chapters[i];
            string id = $"ch{i + 1}", file = id + ".xhtml";
            manifest.Add(Item(id, file));
            spine.Add(new XElement(opf + "itemref", new XAttribute("idref", id)));
            if (chapter.Group != volume)
            {
                volume = chapter.Group;
                current = toc;
                if (volume.Length > 0)
                {
                    current = new XElement(h + "ol");
                    toc.Add(new XElement(h + "li", new XElement(h + "span", volume), current));
                }
            }
            current.Add(new XElement(h + "li", new XElement(h + "a", new XAttribute("href", file), chapter.Title)));
            var body = new XElement(h + "body", new XAttribute("data-mozhou-group", volume),
                new XElement(h + "h1", chapter.Title), Lines(chapter.Content).Select(text => new XElement(h + "p", text)));
            WriteXml(zip, "EPUB/" + file, Page(chapter.Title, body));
        }
        var nav = new XElement(h + "nav", new XAttribute(epub + "type", "toc"), new XElement(h + "h1", "目录"), toc);
        WriteXml(zip, "EPUB/nav.xhtml", Page("目录", new XElement(h + "body", nav)));
        WriteXml(zip, "EPUB/package.opf", new XElement(opf + "package", new XAttribute("version", "3.0"), new XAttribute("unique-identifier", "bookid"), metadata, manifest, spine));
    }
}
