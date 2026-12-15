using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Mozhou.Core;

public sealed partial class ProjectStore
{
    internal string CheckImportDestination(string path)
    {
        ThrowIfDisposed();
        return ValidateDestination(path);
    }

    public void ExportPublication(string destination, bool overwrite = false)
        => WritePublication(destination, overwrite, null);

    private void WritePublication(string destination, bool overwrite, NovelProject? prepared)
    {
        ThrowIfDisposed();
        string extension = Path.GetExtension(destination).ToLowerInvariant();
        if (extension is not (".epub" or ".docx")) throw new IOException("请选择 .docx 或 .epub 文件。");
        string target = ValidateDestination(destination);
        if (!overwrite && File.Exists(target)) throw new IOException("目标已存在，请另选文件名或确认替换。");
        var book = prepared ?? _project ?? Load();
        var chapters = book.Entries.Where(x => x.Kind == "chapter").ToList();
        if (chapters.Count == 0) throw new InvalidDataException("书稿中还没有正文章节。");
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        bool owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    if (extension == ".epub") BookExchange.WriteEpub(zip, book.Title, chapters);
                    else BookExchange.WriteWord(zip, book.Title, chapters);
                }
                stream.Flush(true);
            }
            File.Move(temp, target, overwrite);
            owned = false;
        }
        finally { if (owned) File.Delete(temp); }
    }
}

public static partial class BookExchange
{
    public static NovelProject Import(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".docx" or ".epub")) throw new InvalidDataException("仅支持 .docx 和 .epub 文件。");
        using var input = File.OpenRead(path);
        if (input.Length > 256L << 20) throw new InvalidDataException("文件超过 256 MB，请分卷导入。");
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long remaining = 256L << 20;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName;
            if (parts.Count >= 16000 || entry.Length > remaining)
                throw new InvalidDataException("文件项过多或展开后超过 256 MB，请分卷导入。");
            if (name.Length is 0 or > 1024 || name.StartsWith('/') || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(x => x is ".." or ".") || !parts.TryAdd(name, entry))
                throw new InvalidDataException("文件包含重复或无效路径。");
            remaining -= entry.Length;
        }
        var book = new NovelProject { Title = Path.GetFileNameWithoutExtension(path) };
        if (ext == ".docx") ReadWord(parts, book);
        else ReadEpub(parts, book);
        if (book.Entries.Count == 0) throw new InvalidDataException("未识别到可导入的文字章节。");
        return book;
    }

    public static void CreateDocument(NovelProject book, string path, ProjectStore? current = null)
    {
        if (!Path.GetExtension(path).Equals(".mozhou", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用 .mozhou 扩展名。");
        string target = current?.CheckImportDestination(path) ?? Path.GetFullPath(path);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("请为导入的新书稿选择未使用的文件名。");
        using var store = new ProjectStore(target);
        store.Save(book);
    }

    // Read only known text parts, without extracting files or resolving external entities.
    private static XElement ReadXml(Dictionary<string, ZipArchiveEntry> parts, string path)
    {
        if (!parts.TryGetValue(path, out var part)) throw new InvalidDataException("缺少文档内容：" + path);
        if (part.Length > 64L << 20) throw new InvalidDataException("单个文档部分超过 64 MB，请拆分后再导入。");
        using var input = part.Open();
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 64L << 20,
            MaxCharactersFromEntities = 1024
        });
        var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        // Keep pathological nesting out of the paragraph walkers.
        using var nodes = root.CreateReader();
        while (nodes.Read())
        {
            if (nodes.Depth > 128) throw new InvalidDataException("文档嵌套过深。");
        }
        return root;
    }

    private static void WriteXml(ZipArchive zip, string path, XElement element)
    {
        using var output = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        using var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });
        element.Save(writer);
    }

    private static IEnumerable<string> Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private readonly record struct Paragraph(string Text, int Level = 0);
    private static void AppendChapters(NovelProject book, List<Paragraph> lines, string fallback, string group = "")
    {
        // A level-one heading immediately followed by level two is a volume.
        // Standalone level-one headings and level-two headings are chapters.
        var content = new List<string>();
        string? heading = null;
        void Finish()
        {
            if (heading == null && !content.Any(x => !string.IsNullOrWhiteSpace(x))) { content.Clear(); return; }
            if (book.Entries.Count >= 15000) throw new InvalidDataException("章节过多，请分卷导入。");
            book.Entries.Add(new NovelEntry
            {
                Group = group, Title = heading ?? fallback, Content = string.Join("\r\n", content)
            });
            content.Clear();
            heading = null;
        }
        for (int i = 0; i < lines.Count; ++i)
        {
            var line = lines[i];
            if (line.Level == 0) { content.Add(line.Text); continue; }
            Finish();
            if (line.Text.Length > 4096) throw new InvalidDataException("章节或分卷标题过长，请检查标题样式。");
            if (line.Level == -1 || (line.Level == 1 && i + 1 < lines.Count && lines[i + 1].Level == 2))
                group = line.Text;
            else
                heading = string.IsNullOrWhiteSpace(line.Text) ? $"第{book.Entries.Count + 1}章" : line.Text;
        }
        Finish();
    }
}
