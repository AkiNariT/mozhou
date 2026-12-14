using Mozhou.Core;

internal static class WritingChecks
{
    private static NovelProject Sample() => new()
    {
        Title = "雨夜", Entries = [
            new NovelEntry { Title = "一", Content = "雾港 · 雾港\n天亮，Fog" },
            new NovelEntry { Title = "二", Content = "雾港！FOG" },
            new NovelEntry { Kind = "character", Title = "雾港", Summary = "雾港出身", Tags = "雾港" },
            new NovelEntry { Kind = "memory", Title = "暗号", Content = "雾港" },
            new NovelEntry { Kind = "timeline", Title = "雾港相识", LinkedIds = ["雾港"] },
            new NovelEntry { Kind = "foreshadow", Content = "雾港来信" }
        ],
        Relations = []
    };
    private static void Assert(bool condition, string hint) { if (!condition) throw new Exception(hint); }
    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name);
    }
    public static readonly (string Name, Action<string> Test)[] Cases =
    [
        ("Book search scopes, case, excerpts and exact positions", _ =>
        {
            var p = Sample();
            var all = BookSearch.Find(p, "雾港", SearchArea.All, false);
            Assert(all.Sum(h => h.Count) == 9 && all.Count == 8, "all editable fields");
            Assert(BookSearch.Find(p,"雾港",SearchArea.Prose,false).Sum(h => h.Count) == 3, "chapters only");
            Assert(BookSearch.Find(p,"雾港",SearchArea.Notes,false).Sum(h => h.Count) == 6, "notes only");
            Assert(BookSearch.Find(p,"Fog",SearchArea.Prose,true).Count == 1 &&
                   BookSearch.Find(p,"Fog",SearchArea.All,false).Count == 2, "case sensitivity");
            Assert(all[0].Position(1) == 5 && all[0].Excerpt(1).Contains("雾港"), "second hit");
            Expect<ArgumentException>(() => BookSearch.Find(p, "", SearchArea.All, false));
        }),
        ("Batch replacement is literal, scoped, reversible and leaves structure untouched", _ =>
        {
            var p = Sample();
            var hits = BookSearch.Find(p, "雾港", SearchArea.All, false);
            var selected = hits.Where(hit => hit.Kind != "character").ToList();
            var after = BookSearch.Replace(p, selected, "$1 雾港");
            Assert(after.Entries[0].Content.StartsWith("$1 雾港 · $1 雾港") && after.Entries[2].Title == "雾港", "selected edit");
            Assert(p.Entries[0].Content.StartsWith("雾港") && after.Entries[4].LinkedIds.Single() == "雾港", "input or link changed");
            var single = BookSearch.Replace(p, [hits[0]], "", 1);
            Assert(single.Entries[0].Content.StartsWith("雾港 · \n") && single.Entries[1].Content == p.Entries[1].Content, "single deletion");
            var undo = new BookSearch.UndoStep(after, selected).Apply(after);
            Assert(undo.Entries.Select(x=>x.Content).SequenceEqual(p.Entries.Select(x=>x.Content)), "undo did not restore");
        }),
        ("Search rejects outdated preview and refuses to undo over newer edits", _ =>
        {
            var p = Sample(); var hits = BookSearch.Find(p, "雾港", SearchArea.All, false);
            var after = BookSearch.Replace(p, hits, "新港");
            var newer = after.CreateSaveSnapshot(); newer.Entries[0].Content += "extra";
            Expect<ConflictException>(()=>new BookSearch.UndoStep(after,hits).Apply(newer));
            p.Entries[1].Content = "改动";
            Expect<ConflictException>(()=>BookSearch.Replace(p,hits,"x"));
            Assert(p.Entries[0].Title == "一" && p.Entries[0].Content.StartsWith("雾港"), "partial edit");
        }),
        ("Undo ignores matches whose original spelling already matched the replacement", _ =>
        {
            var p = Sample();
            var hits = BookSearch.Find(p, "fog", SearchArea.Prose, false);
            var changed = BookSearch.Replace(p, hits, "Fog");
            var step = new BookSearch.UndoStep(changed, hits);
            changed.Entries[0].Content += "!";
            var reverted = step.Apply(changed);
            Assert(step.FieldCount == 1 && reverted.Entries[0].Content.EndsWith("Fog!") && reverted.Entries[1].Content.EndsWith("FOG"), "no-op match included in undo");
        }),
        ("Frequent matches stay grouped and oversized replacements are refused", _ =>
        {
            var p = new NovelProject { Entries = [new NovelEntry { Content = new string('舟', 1000000) }] };
            var hits = BookSearch.Find(p, "舟", SearchArea.All, true);
            Assert(hits.Single().Count == 1000000 && hits[0].Position(999999) == 999999, "missing match");
            Expect<InvalidDataException>(() => BookSearch.Replace(p,hits,new string('词', 1000)));
            Assert(p.Entries[0].Content.Length == 1000000, "source damaged");
        }),
        ("Writing ledger persists day and book goals and merges independent windows by date", dir =>
        {
            var a = new WritingLedger(dir, "a", "id"); var b = new WritingLedger(dir, "a", "id");
            var today = new DateOnly(2026, 12, 14);
            a.Update(new() { [today] = 23 }, 1200, 90000);
            b.Update(new() { [today] = -4, [today.AddDays(1)] = 34 });
            var result = a.Read();
            Assert(result.Net(today) == 19 && result.Net(today.AddDays(1)) == 34 && result.Net(today.AddDays(-1)) == 0, "wrong day");
            Assert(result.DailyGoal == 1200 && result.BookGoal == 90000, "lost goals");
            Assert(new WritingLedger(dir,"b","id").Read().Net(today) == 0 && new WritingLedger(dir,"a","other").Read().Net(today) == 0, "copied books shared counts");
            Expect<ArgumentOutOfRangeException>(()=>a.Update(new(),-1,0));
            Assert(a.Read().DailyGoal == 1200, "invalid goal changed stats");
        }),
        ("Deferred writing batches merge once across windows, including interrupted cleanup", dir =>
        {
            var a = new WritingLedger(dir, "a", "id");
            var b = new WritingLedger(dir, "a", "id");
            var day = new DateOnly(2026,12,14);
            a.Update(new() { [day] = 8 }, 800, 12000);
            using (File.Open(a.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                a.Defer(new() { [day] = 4, [day.AddDays(1)] = 6 });
                b.Defer(new() { [day] = -3 });
            }
            var pending = Directory.GetFiles(Path.ChangeExtension(a.FilePath, ".pending"), "*.json");
            Assert(pending.Length == 2, "pending writes overwrote one another");
            var queued = File.ReadAllBytes(pending[0]);
            var totals = b.Update(new() { [day] = 2 });
            Assert(totals.Net(day) == 11 && totals.Net(day.AddDays(1)) == 6 && totals.DailyGoal == 800 && totals.BookGoal == 12000, "lost deferred counts or goals");
            // Simulate an exit between committing totals and removing the corresponding batch.
            File.WriteAllBytes(pending[0], queued);
            Assert(a.Resume().Net(day) == 11 && b.Resume().Net(day.AddDays(1)) == 6 && !File.Exists(pending[0]), "replayed an applied batch");
        }),
        ("Writing ledger refuses to overwrite unreadable data and stores no manuscript", dir =>
        {
            var journal = new WritingLedger(dir, "novel name", "id"); journal.Update(new() { [new(2026,12,14)] = 5 });
            Assert(!File.ReadAllText(journal.FilePath).Contains("novel name"), "leaked title");
            File.WriteAllText(journal.FilePath, "not json");
            Expect<System.Text.Json.JsonException>(() => journal.Update(new(),300,0));
            Assert(File.ReadAllText(journal.FilePath) == "not json", "damaged ledger overwritten");
        })
    ];
}
