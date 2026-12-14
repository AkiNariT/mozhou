using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Mozhou.Core;

internal static class ExchangeChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    private static void Refused(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or ArgumentException) { return; }
        throw new Exception("Expected exchange failure");
    }
    private static NovelProject Sample() => new() { Title = "舟与海 <外传> & 𠀀", Entries = [
        new NovelEntry { Group = "第一卷 & 雨", Title = "初见", Content = "　　第一段&<>。\r\n\r\n保留\t空格 🌊 \r\n" },
        new NovelEntry { Kind = "character", Title = "绝密人物", Content = "不应导出" },
        new NovelEntry { Group = "第一卷 & 雨", Title = "再见", Content = "" },
        new NovelEntry { Group = "", Title = "尾声", Content = "末章" }
    ] };

    internal static IEnumerable<(string Name, Action<string> Test)> Cases => Run();
    private static IEnumerable<(string Name, Action<string> Test)> Run()
    {
        foreach (string ext in new[] { ".docx", ".epub" })
        {
            yield return ($"Exchange {ext} preserves groups, empty chapters, tabs and Unicode and excludes setting entries", dir =>
            {
                var target = Path.Combine(dir, "book" + ext);
                using var input = new ProjectStore(Path.Combine(dir, "novel.mozhou"));
                var original = Sample(); input.Save(original);
                input.ExportPublication(target);
                using (var zip = ZipFile.OpenRead(target))
                {
                    if (ext == ".epub")
                    {
                        var media = zip.Entries.First();
                        Check(media.FullName == "mimetype" && media.Length == 20 && media.CompressedLength == 20, "mimetype must be first and stored");
                        Check(XDocument.Load(zip.GetEntry("EPUB/nav.xhtml")!.Open()).Descendants().Count(x => x.Name.LocalName == "a") == 3, "TOC");
                    }
                    else Check(zip.GetEntry("word/styles.xml") != null && zip.GetEntry("_rels/.rels") != null, "Word parts");
                    foreach (var part in zip.Entries)
                    {
                        using var reader = new StreamReader(part.Open());
                        Check(!reader.ReadToEnd().Contains("不应导出"), "exported non-prose");
                    }
                }
                var loaded = BookExchange.Import(target);
                Check(loaded.Title == original.Title && loaded.Entries.Count == 3 && loaded.Id != original.Id, "new identity");
                foreach (var (old, current) in original.Entries.Where(e => e.Kind == "chapter").Zip(loaded.Entries))
                    Check((old.Group, old.Title, old.Content) == (current.Group, current.Title, current.Content), "text changed");
                var copy = Path.Combine(dir,"converted.mozhou");
                BookExchange.CreateDocument(loaded, copy, input);
                using var verify = new ProjectStore(copy);
                Check(verify.Load().Entries.Count == 3, "open after import");
                Refused(() => BookExchange.CreateDocument(loaded, copy, input));
                Refused(() => BookExchange.CreateDocument(loaded, input.FilePath, input));
                Refused(() => BookExchange.CreateDocument(loaded, target, input));
            });
            yield return ($"Exchange {ext} protects source files, reserved folders and existing exports on failure", dir =>
            {
                using var input = new ProjectStore(dir); var book = Sample(); input.Save(book);
                var target = Path.Combine(dir, "book" + ext);
                File.WriteAllText(target, "original");
                Refused(() => input.ExportPublication(target));
                Refused(() => input.ExportPublication(Path.Combine(dir, "backups", "old" + ext), true));
                Refused(() => input.ExportPublication(Path.Combine(dir, "assets", "old" + ext), true));
                Refused(() => input.ExportPublication(input.FilePath, true));
                var files = Directory.GetFiles(dir).Length;
                book.Entries[0].Content = "bad\0text";
                Refused(() => input.ExportPublication(target, true));
                Check(File.ReadAllText(target) == "original" && Directory.GetFiles(dir).Length == files, "failed export touched destination");
                book.Entries[0].Content = "new";
                input.ExportPublication(target, true);
                Check(BookExchange.Import(target).Entries[0].Content == "new", "confirmed replacement");
            });
        }
        yield return ("Exchange Word resolves localized heading styles, split runs, tabs, line breaks and prefatory text", dir =>
        {
            var path = Path.Combine(dir, "来信.docx");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Add(zip, "word/styles.xml", """<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:style w:styleId="123"><w:name w:val="标题 1"/></w:style></w:styles>""");
                Add(zip, "word/document.xml", """
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
                  <w:p><w:r><w:t>题记</w:t></w:r></w:p>
                  <w:p><w:pPr><w:pStyle w:val="123"/></w:pPr><w:r><w:t>上</w:t><w:t>篇</w:t></w:r></w:p>
                  <w:p><w:r><w:t>甲</w:t><w:tab/><w:t>乙</w:t><w:br/><w:t>丙</w:t></w:r></w:p>
                  <w:p><w:pPr><w:outlineLvl w:val="0"/></w:pPr><w:r><w:t>下篇</w:t></w:r></w:p>
                  <w:p><w:r><w:t>丁</w:t></w:r></w:p>
                </w:body></w:document>
                """);
            }
            var book = BookExchange.Import(path);
            Check(book.Title == "来信" && book.Entries.Count == 3 && book.Entries[0].Content == "题记" &&
                book.Entries[1].Title == "上篇" && book.Entries[1].Content == "甲\t乙\r\n丙" && book.Entries[2].Content == "丁", "heading recognition");
        });
        yield return ("Exchange EPUB follows nested OPF spine and ignores the navigation document and scripts", dir =>
        {
            var path = Path.Combine(dir, "外来.epub");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Add(zip, "META-INF/container.xml", """<container><rootfiles><rootfile full-path="books/index.opf"/></rootfiles></container>""");
                Add(zip, "books/index.opf", """
                    <package><metadata><title>风起</title></metadata>
                     <manifest><item id="a" media-type="application/xhtml+xml" href="../A%20B.xhtml"/>
                     <item id="toc" properties="nav" media-type="application/xhtml+xml" href="nav.xhtml"/>
                     <item id="b" media-type="application/xhtml+xml" href="b.xhtml"/></manifest>
                     <spine><itemref idref="toc"/><itemref idref="b"/><itemref idref="a"/></spine></package>
                    """);
                Add(zip, "A B.xhtml", "<html><head><title>尾声</title></head><body><p>尾文</p></body></html>");
                Add(zip, "books/b.xhtml", "<!DOCTYPE html><html><body><h1>序章</h1><p>海<span>风</span><br/>雨</p><script>隐藏</script></body></html>");
            }
            var book = BookExchange.Import(path);
            Check(book.Title == "风起" && book.Entries.Count == 2 && book.Entries[0].Content == "海风\r\n雨" &&
                book.Entries[0].Title == "序章" && book.Entries[1].Title == "尾声" && book.Entries[1].Content == "尾文", "spine or HTML");
        });
        yield return ("Exchange EPUB preserves chapters sharing a reading page with the navigation list", dir =>
        {
            var book = ImportWithNavigation(dir, """
                <section><h1>目录</h1><nav epub:type="toc"><ol><li><a href="#one">第一章</a></li></ol></nav></section>
                <section id="one"><h1>第一章</h1><p>雾港的信。</p></section>
                """);
            Check(book.Entries.Select(e => (e.Title, e.Content)).SequenceEqual(
                [("第一章", "雾港的信。"), ("第二章", "归来的船。")]), "shared navigation page lost prose or added a chapter");
        });
        yield return ("Exchange EPUB retains a chapter heading separated from prose by navigation", dir =>
        {
            var book = ImportWithNavigation(dir, """
                <h1>第一章</h1><nav epub:type="toc"><ol><li><a href="next.xhtml">第二章</a></li></ol></nav>
                <p>雾港的信。</p>
                """);
            Check(book.Entries.Count == 2 && book.Entries[0].Title == "第一章" && book.Entries[0].Content == "雾港的信。",
                "navigation replaced the chapter heading or prose");
            var volume = ImportWithNavigation(dir, """
                <h1>上卷</h1><nav epub:type="toc"><ol><li><a href="#one">第一章</a></li></ol></nav>
                <h2 id="one">第一章</h2><p>雾港的信。</p>
                """);
            Check(volume.Entries.Count == 2 && volume.Entries[0].Group == "上卷" && volume.Entries[0].Title == "第一章",
                "navigation replaced the volume heading");
        });
        yield return ("Exchange EPUB excludes standalone navigation pages even with an external heading", dir =>
        {
            var book = ImportWithNavigation(dir, """
                <h1>目录</h1><nav epub:type="toc"><ol><li><a href="next.xhtml">第二章</a></li></ol></nav>
                """);
            Check(book.Entries.Count == 1 && book.Entries[0].Title == "第二章" && book.Entries[0].Content == "归来的船。",
                "navigation heading created an empty chapter");
        });
        yield return ("Exchange Word keeps run tabs but ignores tab stops in paragraph formatting", dir =>
        {
            var path = Path.Combine(dir, "制表位.docx");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                Add(zip, "word/document.xml", """
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
                      <w:p><w:pPr><w:pStyle w:val="Heading1"/><w:tabs><w:tab w:val="left" w:pos="720"/></w:tabs></w:pPr>
                        <w:r><w:t>第一章</w:t></w:r></w:p>
                      <w:p><w:pPr><w:tabs><w:tab w:val="left" w:pos="720"/><w:tab w:val="right" w:pos="1440"/></w:tabs></w:pPr>
                        <w:r><w:t>甲</w:t><w:tab/><w:t>乙</w:t></w:r></w:p>
                    </w:body></w:document>
                    """);
            var chapter = BookExchange.Import(path).Entries.Single();
            Check(chapter.Title == "第一章" && chapter.Content == "甲\t乙", "tab stops were treated as typed text");
        });
        yield return ("Exchange refuses malformed XML, unresolved entities, duplicate and escaping package entries", dir =>
        {
            foreach (var (file, xml) in new[] {
                ("../x", "<x/>"), ("word/document.xml", "<broken>"),
                ("extra", "<!DOCTYPE doc [<!ENTITY t SYSTEM 'file:///invalid'>]><doc>&t;</doc>")
            })
            {
                var path = Path.Combine(dir, Guid.NewGuid() + ".docx");
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    Add(zip,file,"<r/>");
                    Add(zip,"word/document.xml",file == "extra" ? xml : """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>有效文字</w:t></w:r></w:p></w:body></w:document>""");
                }
                Refused(() => BookExchange.Import(path));
            }
        });
    }
    private static NovelProject ImportWithNavigation(string dir, string body)
    {
        var path = Path.Combine(dir, Guid.NewGuid() + ".epub");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Add(zip, "META-INF/container.xml", """<container><rootfiles><rootfile full-path="book.opf"/></rootfiles></container>""");
            Add(zip, "book.opf", """
                <package xmlns="http://www.idpf.org/2007/opf"><manifest>
                  <item id="first" properties="nav" media-type="application/xhtml+xml" href="first.xhtml"/>
                  <item id="next" media-type="application/xhtml+xml" href="next.xhtml"/>
                </manifest><spine><itemref idref="first"/><itemref idref="next"/></spine></package>
                """);
            Add(zip, "first.xhtml", $"""
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                  <head><title>导航</title></head><body>{body}</body>
                </html>
                """);
            Add(zip, "next.xhtml", "<html><body><h1>第二章</h1><p>归来的船。</p></body></html>");
        }
        return BookExchange.Import(path);
    }
    private static void Add(ZipArchive zip, string name, string xml)
    {
        using var text = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        text.Write(xml);
    }
}
