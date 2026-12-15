using Mozhou.Core;

internal static class ContinuityChecks
{
    private static NovelProject Sample() => new() { Entries = [
        new() { Title = "旧事", Content = "2010年3月1日 08:15，沈舟在北港。沈舟十二岁。" },
        new() { Title = "归乡", Content = "2010-03-01 08:15，沈舟在南城。沈舟今年20岁。" },
        new() { Kind = "character", Title = "沈舟", Content = "出生于1998年。人物专属。" },
        new() { Kind = "memory", Title = "秘密", Content = "记忆专属" },
        new() { Kind = "chapter-bin", Title = "旧稿", Content = "废稿专属，2010-03-01 08:15，沈舟在江州。" },
        new() { Kind = "foreshadow", Title = "线索", Content = "埋下铜铃。" },
        new() { Kind = "chapter", Title = "番外", Content = "番外专属" }
    ] };
    private static void Assert(bool ok, string why) { if (!ok) throw new Exception(why); }
    public static readonly (string Name, Action<string> Test)[] Cases =
    [
        ("Review checks named ages, same-minute locations and evidence across chapters", _ =>
        {
            var text = Continuity.Scan(Sample());
            Assert(text.Contains("年龄") && text.Contains("12 岁") && text.Contains("20 岁"), text);
            Assert(text.Contains("北港") && text.Contains("南城") && text.Contains("归乡") && text.Contains("旧事"), text);
            Assert(!text.Contains("江州"), "trash was examined");
        }),
        ("Review distinguishes plausible birthday changes, differing times and unrelated names", _ =>
        {
            var b = Sample();
            b.Entries[0].Content = "2010-03-01 08:15，沈舟在北港。沈舟十一岁。";
            b.Entries[1].Content = "2010-12-20 08:15，沈舟在南城。沈舟今年12岁。";
            Assert(Continuity.Scan(b).Contains("未发现"), "plausible birthday flagged");
            b.Entries[1].Content = "2010-03-01 08:15，沈舟在南城。沈舟今年41岁。";
            b.Entries.Add(new NovelEntry {Kind="character",Title="沈舟"});
            Assert(Continuity.Scan(b).Contains("未发现"), "ambiguous actor flagged");
        }),
        ("Review covers invalid dates, chapter order and linked timeline", _ =>
        {
            var b = Sample();
            b.Entries[1].Content = "2010年2月30日。2009年2月1日。";
            StoryPlanner.Save(b, false, null, new("离开", "2008-12-01", Source:b.Entries[0].Id));
            StoryPlanner.Save(b, false, null, new("来访", "2007-10-02", Source:b.Entries[1].Id));
            var text = Continuity.Scan(b);
            Assert(text.Contains("2010年2月30日") && text.Contains("倒叙") && text.Contains("来访"), text);
        }),
        ("Review payload is scoped, redacts unrelated entries and keeps both ends of long chapters", _ =>
        {
            var b = Sample();
            var review = new Continuity(b,b.Entries[1].Id);
            Assert(review.Chapters.Length == 3 && review.Start == 1, "wrong chapters or active index");
            var text = review.Prompt(1,0,0,"核查事件",false);
            Assert(text.Contains("北港") && text.Contains("南城") && !text.Contains("人物专属"), text);
            text = review.Prompt(1,0,0,"核查事件",true);
            Assert(text.Contains("人物专属") && text.Contains("埋下铜铃") && !text.Contains("废稿专属") &&
                !text.Contains("记忆专属") && !text.Contains("番外专属"), text);
            b.Entries[1].Content = "开启"+string.Concat(Enumerable.Repeat("𠮷",12000))+"尾声";
            var longText = new Continuity(b,null).Prompt(1,0,Continuity.SummaryTemplate,"摘要",true);
            Assert(longText.Length <= 24000 && longText.Contains("省略") && longText.Contains("开启") &&
                longText.Contains("尾声") && !longText.Contains("北港") && !longText.Contains("人物专属"), "summary payload");
            new System.Text.UTF8Encoding(false,true).GetBytes(longText);
        }),
        ("Review summary is opt-in, non-destructive and guarded against stale changes", _ =>
        {
            var b = Sample();
            var source = b.Entries[0];
            source.Content = "船进港了。"+new string('字',500)+"。忽然风停了。门开了。";
            source.Summary = "旧摘要";
            var review = new Continuity(b,source.Id);
            var summary = Continuity.Extract(source.Content);
            Assert(summary.Length <= 240 && summary.Contains("进港") && summary.Contains("门开了"),summary);
            var draft = review.ApplySummary(b,0,summary);
            Assert(source.Summary=="旧摘要" && draft.Entries[0].Summary==summary && draft.Entries[0].Content==source.Content,"mutating original");
            source.Content+="改变";
            try { review.ApplySummary(b,0,summary); }
            catch(InvalidOperationException) { return; }
            throw new Exception("accepted stale source");
        }),
        ("Review is cancellable and does not trust a deleted active chapter", _ =>
        {
            var b=Sample();
            Assert(new Continuity(b,b.Entries[4].Id).Start==0,"trash initially active");
            try { Continuity.Scan(b,new CancellationToken(true)); }
            catch(OperationCanceledException){return;}
            throw new Exception("ignored cancellation");
        })
    ];
}
