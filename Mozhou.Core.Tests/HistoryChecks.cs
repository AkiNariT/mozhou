using System.IO.Compression;
using System.Text.Json;
using Mozhou.Core;

internal static partial class SingleFileDocumentChecks
{
    private const string OldHistory = "backups/project-20010101-000000-0000000-legacy.json";
    private const string Previous = "project.mozhou.json.bak";
    private static NovelProject Book() => new()
    {
        Title = "雪山 🌊",
        Entries = [new NovelEntry { Title = "序章", Content = string.Concat(Enumerable.Repeat("雪落京城，𠀀\r\n", 12500)) }]
    };

    private static IEnumerable<(string Name, Action<string> Test)> HistoryCases()
    {
        yield return ("History failed folder restore at the retention limit preserves even the oldest selected version", dir =>
        {
            using var store = new ProjectStore(dir);
            var book = new NovelProject { Title = "old" }; store.Save(book);
            var old = File.ReadAllBytes(store.FilePath);
            book.Title = "now"; store.Save(book);
            for (int i = 0; i < 29; i++) File.WriteAllBytes(Path.Combine(dir, "backups", $"project-1000{i:00}.json"), old);
            var names = store.ListHistory();
            using (var reader = new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { store.RestoreHistory(names.Last()); throw new Exception("locked restore should fail"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            True(store.ListHistory().SequenceEqual(names), "failed restore pruned or added history");
            True(store.Load().Title == "now" && store.RestoreHistory(names.Last()).Title == "old", "retry failed");
            True(store.ListHistory().Count == 30, "restore did not enforce retention");
        });
        yield return ("History from an older ZIP exporter is decoded exactly once in folders and conversions", dir =>
        {
            var path = Path.Combine(dir, "oldzip.mozhou");
            using var src = new ProjectStore(path); var book = Book(); src.Save(book);
            var doc = new SingleFileDocument(path); var previous = doc.ReadFile(Project)!;
            book.Title = "新版"; src.Save(book);
            var key = src.ListHistory().Single();
            // The old ZIP exporter wrote raw SQLite blobs. Read that same physical value via a non-history row.
            using (var raw = new RawDatabase(path))
                raw.Execute($"INSERT INTO files SELECT 'assistant-chat.json',content FROM files WHERE name='{key}'");
            var encoded = doc.ReadFile("assistant-chat.json")!;
            True(encoded.Length < previous.Length / 2, "not a compressed fixture");
            var folder = Path.Combine(dir, "folder");
            Directory.CreateDirectory(Path.Combine(folder, "backups"));
            File.WriteAllBytes(Path.Combine(folder, Project), doc.ReadFile(Project)!);
            File.WriteAllBytes(Path.Combine(folder, key), encoded);
            using var legacy = new ProjectStore(folder);
            var copy = Path.Combine(dir, "converted.mozhou");
            legacy.SaveDocumentCopy(copy, legacy.Load());
            Same(previous, new SingleFileDocument(copy).ReadFile(key), "double-encoded history");
            var zip = Path.Combine(dir, "standard.zip"); legacy.CreateBackup(zip);
            using var archive = ZipFile.OpenRead(zip);
            using var input = archive.GetEntry(key)!.Open(); using var output = new MemoryStream(); input.CopyTo(output);
            Same(previous, output.ToArray(), "packed ZIP entry");
            True(legacy.RestoreHistory(key).Title == "雪山 🌊", "old ZIP recovery failed");
        });
        yield return ("History restores removed image references and refuses missing images without overwriting text", dir =>
        {
            var path = Path.Combine(dir, "pictures.mozhou"); var picture = Path.Combine(dir, "image.png");
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            File.WriteAllBytes(picture, png);
            using var store = new ProjectStore(path); var book = Book();
            var descriptor = store.Images.Import(picture); book.Entries[0].Images.Add(descriptor);
            store.Save(book); book.Entries[0].Images.Clear(); store.Save(book);
            var key = store.ListHistory().Single();
            var restored = store.RestoreHistory(key);
            Same(png, File.ReadAllBytes(store.Images.ResolvePath(restored.Entries[0].Images.Single())), "restored image bytes");
            store.RestorePrevious();
            new SingleFileDocument(path).WriteFiles(new Dictionary<string, byte[]?> { ["assets/images/" + descriptor.FileName] = null });
            Throws<FileNotFoundException>(() => store.RestoreHistory(key));
            True(store.Load().Entries[0].Images.Count == 0, "restored with missing images");
        });
        foreach (var format in new[] { "series.mozhou", "folder" })
        {
            yield return ($"History {format} rejects another novel's previous save even before Load, but still rescues a broken main", dir =>
            {
                var path = Path.Combine(dir, format);
                using var store = new ProjectStore(path);
                var book = new NovelProject { Title = "第一部" };
                store.Save(book); book.Title = "第一部修订"; store.Save(book);
                var log = store.ListHistory();
                void Seed(string name, byte[] bytes)
                {
                    if (store.IsDocument) new SingleFileDocument(path).WriteFiles(new Dictionary<string,byte[]?> { [name] = bytes });
                    else File.WriteAllBytes(Path.Combine(path, name), bytes);
                }
                Seed(Previous, JsonSerializer.SerializeToUtf8Bytes(new NovelProject { Title = "别的书" }));
                Throws<ConflictException>(() => store.RestorePrevious());
                using var unopened = new ProjectStore(path);
                Throws<ConflictException>(() => unopened.RestorePrevious());
                True(store.Load().Id == book.Id && store.ListHistory().SequenceEqual(log), "foreign backup changed the current book");
                Seed(Previous, JsonSerializer.SerializeToUtf8Bytes(book));
                Seed(Project, "{broken"u8.ToArray());
                True(unopened.RestorePrevious().Id == book.Id, "failed to rescue a damaged main without a baseline");
            });
            yield return ($"History {format} repeated and identical restores preserve all versions and the undo target", dir =>
            {
                var path = Path.Combine(dir, format);
                using var store = new ProjectStore(path);
                var book = new NovelProject { Title = "同名" };
                for (int i = 1; i <= 30; i++) { book.Description = i.ToString(); store.Save(book); }
                True(store.RestorePrevious().Description == "29", "metadata-only change was ignored");
                var names = store.ListHistory();
                True(names.Count == 30 && store.RestorePrevious().Description == "29"
                    && store.ListHistory().SequenceEqual(names), "repeat previous evicted a valid archive");
                True(store.RestoreHistory(names[0]).Description == "30", "undo failed");
                var afterUndo = store.ListHistory();
                True(store.RestoreHistory(names[0]).Description == "30" && store.ListHistory().SequenceEqual(afterUndo)
                    && store.RestorePrevious().Description == "29", "an identical named restore rotated the previous version");
            });
            yield return ($"History {format} restores an older snapshot, keeps chat and reverses via previous", dir =>
            {
                var path = Path.Combine(dir, format);
                using var store = new ProjectStore(path);
                var book = Book(); store.Save(book); var first = book.Title;
                var firstBytes = store.IsDocument ? new SingleFileDocument(path).ReadFile(Project)! : File.ReadAllBytes(store.FilePath);
                book.Title = "中稿"; store.Save(book); var name = store.ListHistory().Single();
                book.Title = "终稿"; store.Save(book); store.SaveChat("[5]"u8.ToArray());
                True(store.ListHistory().Last() == name, "history order");
                True(store.RestoreHistory(name).Title == first, "wrong restoration");
                Same(firstBytes, store.IsDocument ? new SingleFileDocument(path).ReadFile(Project) : File.ReadAllBytes(store.FilePath), "restored bytes");
                Same("[5]"u8.ToArray(), store.ReadChat(), "chat was rolled back");
                using var next = new ProjectStore(path);
                True(next.Load().Title == first && next.RestorePrevious().Title == "终稿", "restore was not reversible");
            });
            yield return ($"History {format} refuses stale, unrelated and invalid snapshots without changing current text", dir =>
            {
                var path = Path.Combine(dir, format);
                using var store = new ProjectStore(path);
                var book = Book(); store.Save(book); book.Title = "中稿"; store.Save(book);
                using var stale = new ProjectStore(path); stale.Load();
                var name = stale.ListHistory().Single();
                book.Title = "终稿"; store.Save(book);
                Throws<ConflictException>(() => stale.RestoreHistory(name));
                var other = JsonSerializer.SerializeToUtf8Bytes(Book());
                void Seed(byte[] bytes)
                {
                    if (store.IsDocument) new SingleFileDocument(path).WriteFiles(new Dictionary<string,byte[]?> { [OldHistory] = bytes });
                    else File.WriteAllBytes(Path.Combine(path, OldHistory), bytes);
                }
                Seed(other); Throws<ConflictException>(() => store.RestoreHistory(OldHistory));
                Seed("null"u8.ToArray()); Throws<InvalidDataException>(() => store.RestoreHistory(OldHistory));
                Throws<InvalidDataException>(() => store.RestoreHistory("backups/../project.mozhou.json"));
                Throws<InvalidDataException>(() => store.RestoreHistory(Project));
                True(store.Load().Title == "终稿" && store.RestorePrevious().Title == "中稿", "rejected restore changed current or previous");
            });
        }
        yield return ("History single document restores a raw old row and a new row in the same session", dir =>
        {
            var path = Path.Combine(dir, "mixed.mozhou");
            using var store = new ProjectStore(path); var book = Book(); store.Save(book);
            using (var raw = new RawDatabase(path)) raw.Execute($"INSERT INTO files SELECT '{OldHistory}',content FROM files WHERE name='{Project}'");
            book.Title = "二稿"; store.Save(book); book.Title = "三稿"; store.Save(book);
            var second = store.ListHistory()[0];
            True(store.RestoreHistory(OldHistory).Title == "雪山 🌊", "old history");
            True(store.RestoreHistory(second).Title == "二稿", "new history");
        });
        yield return ("History integrity errors block restore, copy and ZIP without harming independent snapshots", dir =>
        {
            foreach (var change in new[] { "substr(content,1,length(content)-1)", "substr(content,1,8)||x'ffffff7f'||substr(content,13)",
                "substr(content,1,12)||zeroblob(32)||substr(content,45)", "content||x'00'", "substr(content,1,7)||x'fe'||substr(content,9)" })
            {
                var path = Path.Combine(dir, Guid.NewGuid() + ".mozhou");
                using var store = new ProjectStore(path); var book = Book(); store.Save(book);
                book.Title = "二稿"; store.Save(book);
                var name = store.ListHistory().Single();
                book.Title = "三稿"; store.Save(book);
                using (var raw = new RawDatabase(path)) raw.Execute($"UPDATE files SET content=CAST({change} AS BLOB) WHERE name='{name}'");
                var before = File.ReadAllBytes(path);
                var copy = Path.Combine(dir, "bad.mozhou"); var zip = Path.Combine(dir, "bad.zip");
                Throws<InvalidDataException>(() => store.RestoreHistory(name));
                Throws<InvalidDataException>(() => store.CreateBackup(zip));
                Throws<InvalidDataException>(() => store.SaveDocumentCopy(copy, book));
                Same(before, File.ReadAllBytes(path), "rejected operation changed source");
                True(!File.Exists(copy) && !File.Exists(zip), "bad backup published");
                True(store.Load().Title == "三稿" && store.RestoreHistory(store.ListHistory()[0]).Title == "二稿", "other history was lost");
            }
        });
        yield return ("History saves keep 30 independent snapshots with bounded growth and byte-exact ZIP", dir =>
        {
            var path = Path.Combine(dir, "history.mozhou");
            using var store = new ProjectStore(path);
            var book = Book(); store.Save(book);
            var document = new SingleFileDocument(path);
            var expected = new Queue<byte[]>();
            for (int i = 1; i <= 34; i++)
            {
                expected.Enqueue(document.ReadFile(Project)!);
                if (expected.Count > 30) expected.Dequeue();
                book.Title = i.ToString(); store.Save(book);
            }
            var names = document.ListFiles("backups/");
            True(names.Count == 30, "retention changed");
            Same(expected.Last(), document.ReadFile(Previous), "previous was not preserved");
            var target = Path.Combine(dir, "history.zip"); store.CreateBackup(target);
            using var archive = ZipFile.OpenRead(target);
            foreach (var (name, bytes) in names.Zip(expected))
            {
                Same(bytes, document.ReadFile(name), name);
                using var input = archive.GetEntry(name)!.Open(); using var output = new MemoryStream();
                input.CopyTo(output); Same(bytes, output.ToArray(), "ZIP " + name);
            }
            True(new FileInfo(path).Length < expected.Peek().Length * 5L, "repetitive history stored at full size");
        });
        yield return ("History Save As compresses old uncompressed rows without changing source, bytes or chat", dir =>
        {
            var path = Path.Combine(dir, "original.mozhou"); var copy = Path.Combine(dir, "new.mozhou");
            using var store = new ProjectStore(path); var book = Book(); store.Save(book);
            var document = new SingleFileDocument(path); var first = document.ReadFile(Project)!;
            using (var raw = new RawDatabase(path))
                for (int i = 0; i < 6; i++)
                    raw.Execute($"INSERT INTO files SELECT 'backups/project-2001010{i}.json',content FROM files WHERE name='{Project}'");
            book.Title = "换名"; store.Save(book); store.SaveChat("[123]"u8.ToArray());
            var before = File.ReadAllBytes(path);
            store.SaveDocumentCopy(copy, book);
            Same(before, File.ReadAllBytes(path), "saving compact copy touched original");
            var result = new SingleFileDocument(copy);
            Same("[123]"u8.ToArray(), result.ReadFile("assistant-chat.json"), "lost chat");
            True(result.ListFiles("backups/").Count == 7, "old rows lost");
            foreach (var name in result.ListFiles("backups/")) Same(first, result.ReadFile(name), name);
            True(new FileInfo(copy).Length < before.Length / 2, "old history not compacted");
        });
        yield return ("History compression is transparent for folder conversion and raw damaged history", dir =>
        {
            var path = Path.Combine(dir, "folder"); var target = Path.Combine(dir, "converted.mozhou");
            using var store = new ProjectStore(path); var book = Book(); store.Save(book);
            var original = File.ReadAllBytes(store.FilePath);
            for (int i = 0; i < 7; i++) { book.Title = "v" + i; store.Save(book); }
            var invalid = Enumerable.Repeat((byte)0xff, 18000).ToArray();
            File.WriteAllBytes(Path.Combine(path, OldHistory), invalid);
            store.SaveDocumentCopy(target, book);
            var converted = new SingleFileDocument(target);
            foreach (var file in Directory.GetFiles(Path.Combine(path, "backups")))
                Same(File.ReadAllBytes(file), converted.ReadFile("backups/" + Path.GetFileName(file)), "conversion changed old backup");
            True(new FileInfo(target).Length < original.Length * 4L, "conversion did not compress old history");
        });
    }
}
