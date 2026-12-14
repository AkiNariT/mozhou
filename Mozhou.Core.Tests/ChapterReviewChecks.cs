using Mozhou.Core;

internal static class ChapterReviewChecks
{
    private static void Expect(bool condition, string hint = "unexpected result")
    { if (!condition) throw new Exception(hint); }
    private static void Throws<T>(Action run) where T : Exception
    { try { run(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }

    private static NovelProject Sample() => new() { Entries = [
        new NovelEntry { Id = "a", Title = "一", Content = "旧稿" },
        new NovelEntry { Id = "n", Title = "资料", Kind = "note" },
        new NovelEntry { Id = "b", Title = "二", Content = "下一章" },
        new NovelEntry { Id = "c", Title = "三", Content = "第三章" }
    ] };

    public static IEnumerable<(string Name, Action<string> Test)> Cases
    {
        get
        {
            foreach (var location in new[] { "book.mozhou", "legacy" })
                yield return ($"Read-only chapter preview {location} does not change live book, baselines or archives", dir =>
                {
                    var file = Path.Combine(dir, location);
                    using var s = new ProjectStore(file);
                    var p = Sample(); p.Entries[0].Content = new string('旧', 12000);
                    s.Save(p); p.Entries[0].Content = "新稿"; s.Save(p);
                    var history = s.ListHistory();
                    var name = history.Single();
                    byte[] before = File.ReadAllBytes(s.FilePath);
                    var old = s.ReadChapterHistory(name);
                    Expect(old.Count == 3 && old[0].Content.Length == 12000 && p.Entries[0].Content == "新稿");
                    Expect(before.SequenceEqual(File.ReadAllBytes(s.FilePath)) && history.SequenceEqual(s.ListHistory()));
                    Throws<InvalidDataException>(() => s.ReadChapterHistory("project.mozhou.json"));
                    Throws<InvalidDataException>(() => s.ReadChapterHistory("backups/../project-hack.json"));
                    using var fresh = new ProjectStore(file);
                    Throws<InvalidOperationException>(() => fresh.ReadChapterHistory(name));
                    p.Entries[0].Content = "新稿继续"; s.Save(p);
                    Expect(s.RestorePrevious().Entries[0].Content == "新稿", "preview changed the save baseline");
                });
            yield return ("Repeated chapter previews avoid full unpacking but detect replaced or removed history", dir =>
            {
                var file = Path.Combine(dir, "preview.mozhou");
                using var store = new ProjectStore(file);
                var book = Sample();
                book.Entries[0].Content = new string('月', 200000);
                store.Save(book); book.Entries[0].Content = "新稿"; store.Save(book);
                var name = store.ListHistory().Single();
                var preview = store.ReadChapterHistory(name);
                long start = GC.GetAllocatedBytesForCurrentThread();
                var again = store.ReadChapterHistory(name);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
                Expect(again[0].Content.Length == 200000 && allocated < 200000, $"repeated preview allocated {allocated} bytes");
                var doc = new SingleFileDocument(file);
                doc.WriteFiles(new Dictionary<string, byte[]?> { [name] = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(book) });
                Expect(store.ReadChapterHistory(name)[0].Content == "新稿" && preview[0].Content.Length == 200000);
                doc.WriteFiles(new Dictionary<string, byte[]?> { [name] = null });
                Throws<FileNotFoundException>(() => store.ReadChapterHistory(name));
            });
            yield return ("Chapter preview excludes history from a different novel", dir =>
            {
                using var store = new ProjectStore(dir);
                var p = Sample(); store.Save(p); store.Save(p);
                var name = store.ListHistory().Single();
                File.WriteAllText(Path.Combine(dir, name), System.Text.Json.JsonSerializer.Serialize(Sample()));
                Throws<ConflictException>(() => store.ReadChapterHistory(name));
            });
            yield return ("Chapter matching uses stable IDs including renamed, deleted and new chapters", _ =>
            {
                var p = Sample(); var left = ChapterReview.Capture(p);
                p.Entries[0].Title = "改名"; p.Entries.RemoveAt(2);
                p.Entries.Add(new NovelEntry { Title="二", Content="新章" });
                var pairs = ChapterReview.Pair(left, ChapterReview.Capture(p));
                Expect(pairs.Count == 4 && pairs.Single(x=>x.Id=="a").State == "修改" &&
                    pairs.Count(x=>x.State=="移除")==1 && pairs.Count(x=>x.State=="新增")==1);
                var delta = ChapterReview.Compare(pairs.Single(x=>x.Id=="a"));
                Expect(delta.Count(x=>x.Changed)==1 && delta[0].Field == "章名" && delta[0].After == "改名");
            });
            yield return ("Paragraph comparison keeps repeated lines, empty lines, Unicode and shifted matches", _ =>
            {
                var rows = ChapterReview.Lines("一\r\n二\r\n\n三\n三\n甲😀好\n", "零\n一\n二\n\n三\n三\n甲😃好\n");
                Expect(rows.Count(x=>x.Changed)==2 && rows[0].Before == null && rows[0].After=="零");
                var row = rows.Single(r=>r.Before=="甲😀好");
                Expect(row.OldMark=="😀" && row.NewMark=="😃" && row.Prefix=="甲" && row.Suffix=="好");
                Expect(rows.Last().Before=="" && rows.Last().After=="");
            });
            yield return ("Diff reconstructs both original texts under insertions, deletions and replacement blocks", _ =>
            {
                var rng = new Random(311);
                for(int k=0;k<150;k++)
                {
                    string Draw() => string.Join('\n', Enumerable.Range(0,rng.Next(1,32)).Select(_=>rng.Next(0,6).ToString()));
                    string a=Draw(), b=Draw(); var rows = ChapterReview.Lines(a,b);
                    Expect(string.Join('\n', rows.Where(r=>r.Before!=null).Select(r=>r.Before))==a);
                    Expect(string.Join('\n', rows.Where(r=>r.After!=null).Select(r=>r.After))==b);
                }
            });
            yield return ("Large diff stays bounded and cancellation is honored", _ =>
            {
                var a = string.Join('\n', Enumerable.Range(0,9000).Select(i=>"旧"+i));
                var b = string.Join('\n', Enumerable.Range(0,9000).Select(i=>"新"+i));
                var rows = ChapterReview.Lines(a, b);
                Expect(rows.Count==9000 && rows.All(r=>r.Changed));
                Throws<OperationCanceledException>(() => ChapterReview.Lines(a, b, new CancellationToken(true)));
            });
            yield return ("Moving chapters keeps other slots and identities fixed and rejects stale IDs", _ =>
            {
                var p=Sample();
                string Order() => string.Join("",p.Entries.Select(e=>e.Id));
                Expect(ChapterReview.Move(p, "a", "c", true) && Order()=="bnca");
                Expect(!ChapterReview.Move(p, "a", "c", true) && !ChapterReview.Move(p,"b","b",false));
                Expect(!ChapterReview.Move(p,"a","missing",false) && !ChapterReview.Move(p,"n","b",true));
                Expect(ChapterReview.Move(p, "a", "b", false) && Order()=="anbc");
                Expect(ChapterReview.Move(p, "c", "a", true) && Order()=="ancb");
            });
        }
    }
}
