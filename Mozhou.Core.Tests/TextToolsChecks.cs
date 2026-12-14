using Mozhou.Core;

internal static class TextToolsChecks
{
    private static void Check(bool value, string why) { if (!value) throw new Exception(why); }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static NovelProject Book() => new()
    {
        Entries = [
            new NovelEntry { Title = "前", Content = "霁月儿说：再接再励。再接再励！" },
            new NovelEntry { Kind = "note", Content = "再接再励、霁月" },
            new NovelEntry { Title = "后", Content = "霁月问阿月，霁月儿不知。霁月的身份证号。" },
            new NovelEntry { Id = "a", Kind = "character", Title = "霁月" },
            new NovelEntry { Id = "b", Kind = "character", Title = "霁月儿" },
            new NovelEntry { Id = "c", Kind = "character", Title = "小唐" }
        ]
    };

    public static readonly (string Name, Action<string> Test)[] Cases =
    [
        ("Proofreading groups repeat hits by chapter and rule, preserves source and allows one correction", _ =>
        {
            var p = Book();
            var rows = TextTools.Proofread(p, TextTools.ParseRules(TextTools.DefaultRules));
            var error = rows.Single(x => x.Hit.Query == "再接再励");
            Check(error.Hit.Count == 2 && error.Suggestion == "再接再厉", "typo");
            Check(rows.Any(x => x.Hit.Query == "身份证号" && x.Suggestion.Length == 0), "sensitive");
            var changed = BookSearch.Replace(p, [error.Hit], error.Suggestion, 1);
            Check(changed.Entries[0].Content.EndsWith("再接再励。再接再厉！") && p.Entries[0].Content.EndsWith("再接再励！"), "single correction");
            Check(TextTools.Proofread(p, TextTools.ParseRules("身份证号"), p.Entries[0].Id).Count == 0, "chapter filter");
            p.Entries[0].Content = "changed"; Throws<ConflictException>(() => BookSearch.Replace(p, [error.Hit], "X", 0));
        }),
        ("User rules handle literal terms, duplicates, imports and malformed suggestions", _ =>
        {
            var rules = TextTools.ParseRules("  身份证号\n\n再接再励=>旧值\r\n再接再励\t再接再厉\n🌊.*");
            Check(rules.Count == 3 && rules["再接再励"] == "再接再厉" && rules["🌊.*"] == "", "rule parsing");
            Throws<InvalidDataException>(() => TextTools.ParseRules("=>不正确"));
            Throws<InvalidDataException>(() => TextTools.ParseRules("错=>"));
            Throws<InvalidDataException>(() => TextTools.ParseRules("错=>错"));
            Throws<InvalidDataException>(() => TextTools.ParseRules(new string('字', 129)));
        }),
        ("Local word lists and per-book aliases reject conflicting writes and stay separate", dir =>
        {
            var a = TextToolFiles.Rules(dir); var b = TextToolFiles.Rules(dir);
            Check(a.Text.Contains("再接再励"), "no default rules");
            a.Save("自定义词"); Throws<ConflictException>(() => b.Save("other"));
            Check(TextToolFiles.Rules(dir).Text == "自定义词", "list not retained");
            var aliases = TextToolFiles.Aliases(dir, "A");
            aliases.Save(TextTools.SerializeAliases(new() { ["a"] = "阿月" }));
            Check(TextTools.ParseAliases(TextToolFiles.Aliases(dir, "A").Text)["a"] == "阿月" &&
                  TextTools.ParseAliases(TextToolFiles.Aliases(dir, "B").Text).Count == 0, "aliases leak");
        }),
        ("Character mentions use chapter order, longest name, distinct aliases and exact positions", _ =>
        {
            var book = Book();
            var stats = TextTools.Characters(book, new() { ["a"] = "阿月，霁月, 阿月" });
            var a = stats.Single(x => x.Id == "a"); var b = stats.Single(x => x.Id == "b");
            Check(a.Total == 3 && a.Chapters.Single().Number == 2, "name or alias double counted");
            Check(b.Total == 2 && b.Chapters.Count == 2 && b.Chapters[1].Hit.First == 6, "wrong positions");
            Check(stats.Single(x => x.Id == "c").Total == 0, "unseen character hidden");
            Check(TextTools.Characters(book, new() { ["a"] = "阿月", ["b"] = "阿月" })
                .Where(x => x.Id != "c").All(x => x.Ambiguous.Contains("阿月") && x.Total == 2), "ambiguous alias counted as both people");
        }),
        ("Repeated matches stay bounded, overlapping matches respect literal replacement and cancellation", _ =>
        {
            var p = Book(); p.Entries[0].Content = new string('雾', 100001);
            var rules = TextTools.ParseRules("雾雾=>雾\n雾");
            var rows = TextTools.Proofread(p, rules);
            Check(rows.Count == 2 && rows.Single(r => r.Hit.Query == "雾雾").Hit.Count == 50000, "duplicate match");
            var canceled = new CancellationToken(true);
            Throws<OperationCanceledException>(() => TextTools.Proofread(p, rules, null, canceled));
            Throws<OperationCanceledException>(() => TextTools.Characters(p, new(), canceled));
        })
    ];
}
