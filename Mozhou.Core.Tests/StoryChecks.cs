using Mozhou.Core;

internal static class StoryChecks
{
    private static NovelProject Sample() => new() { Entries =
    [
        new NovelEntry { Kind = "chapter", Id = "A", Title = "山雨" },
        new NovelEntry { Kind = "note", Id = "note", Title = "资料" },
        new NovelEntry { Kind = "chapter", Id = "B", Title = "渡口" },
        new NovelEntry { Kind = "chapter", Id = "C", Title = "渡口" }
    ] };
    private static void Expect(bool value) { if (!value) throw new Exception("Unexpected story planner state"); }
    private static void Rejected(Action attempt)
    {
        try { attempt(); } catch (ArgumentException) { return; }
        throw new Exception("Invalid story data accepted");
    }

    internal static IEnumerable<(string Name, Action<string> Test)> Cases => BuildCases();
    private static IEnumerable<(string Name, Action<string> Test)> BuildCases()
    {
        yield return ("Story timeline accepts fictional times and sorts dates, custom positions and chapters independently", _ =>
        {
            var p = Sample();
            var a = StoryPlanner.Save(p, false, null, new("会合", "2026-12-1", "同伴", "雨中相见", "C"));
            var b = StoryPlanner.Save(p, false, null, new("分别", "2026-3-2", "", "夜游", "A"));
            var c = StoryPlanner.Save(p, false, null, new("独白", "景和三年 · 早春"));
            var board = new StoryPlanner(p, "A");
            Expect(board.Rows(false, StoryOrder.Time).Select(x => x.Id).SequenceEqual([b, a, c]));
            Expect(board.Rows(false, StoryOrder.Source).Select(x => x.Id).SequenceEqual([b, a, c]));
            Expect(board.Rows(false).Single(x => x.Id == c).Fields.Group == "景和三年 · 早春");
            Expect(board.Rows(false, query: "同伴").Single().Id == a && board.Rows(false, query: "夜游").Single().Id == b);
            Expect(board.Rows(false, filter: StoryFilter.Here).Single().Id == b);
            Expect(StoryPlanner.Move(p, b, -1) && !StoryPlanner.Move(p, b, -1));
            Expect(new StoryPlanner(p, null).Rows(false).Select(x => x.Id).SequenceEqual([b, a, c]));
            Expect(p.Entries.Take(4).Select(e => e.Id).SequenceEqual(["A", "note", "B", "C"]));
            StoryPlanner.Delete(p, b);
            Expect(new StoryPlanner(p, null).Rows(false).Count == 2);
        });
        yield return ("Story reminders distinguish planned, due, overdue, resolved and reopened clues", _ =>
        {
            var p = Sample();
            var seed = new StoryFields("红线", Source: "A", Due: "B");
            var id = StoryPlanner.Save(p, true, null, seed);
            StoryState State(string? here) => new StoryPlanner(p, here).Rows(true).Single().State;
            Expect(State(null) == StoryState.Pending && State("A") == StoryState.Pending);
            Expect(State("B") == StoryState.Due && State("C") == StoryState.Overdue);
            Expect(new StoryPlanner(p, "C").Rows(true, filter: StoryFilter.Due).Single().Id == id);
            StoryPlanner.Save(p, true, id, seed with { Resolved = true, Paid = "C" });
            var board = new StoryPlanner(p, "C");
            Expect(State("C") == StoryState.Resolved && board.Rows(true, filter: StoryFilter.Due).Count == 0);
            Expect(board.Rows(true, filter: StoryFilter.Here).Single().Paid!.Id == "C");
            StoryPlanner.Save(p, true, id, seed);
            Expect(State("C") == StoryState.Overdue && new StoryPlanner(p, "C").Rows(true).Single().Paid == null);
        });
        yield return ("Story links survive duplicate titles, renaming and reordering, then flag deleted chapters", _ =>
        {
            var p = Sample();
            var id = StoryPlanner.Save(p, true, null, new("密印", Source: "A", Due: "B"));
            p.Entries[2].Title = "城门";
            (p.Entries[2], p.Entries[3]) = (p.Entries[3], p.Entries[2]);
            var card = new StoryPlanner(p, "C").Rows(true, query: "城门").Single();
            Expect(card.State == StoryState.Pending && card.Due!.Number == 3);
            (p.Entries[0], p.Entries[3]) = (p.Entries[3], p.Entries[0]);
            Expect(new StoryPlanner(p, "C").Rows(true, filter: StoryFilter.Broken).Single().Id == id);
            p.Entries.RemoveAll(e => e.Id == "A");
            foreach (var e in p.Entries) e.LinkedIds.Remove("A");
            var broken = new StoryPlanner(p, "B").Rows(true, filter: StoryFilter.Broken).Single();
            Expect(broken.Source == null && broken.Due!.Id == "B" && broken.Fields.Source == "A");
            StoryPlanner.Save(p, true, id, broken.Fields with { Source = null });
            Expect(new StoryPlanner(p, "B").Rows(true).Single().State == StoryState.Due);
        });
        yield return ("Story validation blocks invalid links and cross-kind edits before changing a draft", _ =>
        {
            var p = Sample();
            Rejected(() => StoryPlanner.Save(p, true, null, new("  ")));
            Rejected(() => StoryPlanner.Save(p, false, "A", new("正文")));
            Rejected(() => StoryPlanner.Save(p, false, null, new("不在正文", Source: "note")));
            Rejected(() => StoryPlanner.Save(p, true, null, new("时间倒挂", Source: "B", Due: "A")));
            Rejected(() => StoryPlanner.Save(p, true, null, new("提前回收", Source: "B", Resolved: true, Paid: "A")));
            Rejected(() => StoryPlanner.Delete(p, "note"));
            Expect(p.Entries.Count == 4 && p.Entries[0].Title == "山雨");
        });
        foreach (var target in new[] { "legacy", "story.mozhou" })
            yield return ($"Story {target} saves snapshot data, restores linked clues and carries events to a complete copy", dir =>
            {
                using var store = new ProjectStore(Path.Combine(dir, target));
                var p = Sample();
                var seed = new StoryFields("雾港旧信", "前传", "海港", "潮汐", "A", "B");
                var id = StoryPlanner.Save(p, true, null, seed);
                StoryPlanner.Save(p, false, null, new("收到信", "第三日", Source: "A"));
                store.Save(p);
                var draft = p.CreateSaveSnapshot();
                StoryPlanner.Save(draft, true, id, seed with { Paid = "C", Resolved = true });
                Expect(new StoryPlanner(p, "C").Rows(true).Single().State == StoryState.Overdue);
                store.Save(draft);
                var restored = store.RestoreHistory(store.ListHistory().Single());
                Expect(new StoryPlanner(restored, "C").Rows(true).Single().Fields == seed);
                var destination = Path.Combine(dir, "copy.mozhou");
                store.SaveDocumentCopy(destination, restored);
                using var copy = new ProjectStore(destination);
                var board = new StoryPlanner(copy.Load(), "B");
                Expect(board.Rows(false).Single().Fields.Group == "第三日" && board.Rows(true).Single().State == StoryState.Due);
            });
    }
}
