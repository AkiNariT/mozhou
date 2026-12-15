using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Mozhou.Core;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static void TestTools()
    {
        string root = Directory.CreateTempSubdirectory("mozhou-mac-tools-").FullName;
        var owner = new Window { Width = 780, Height = 560 };
        static void Drain(Task task)
        {
            var start = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && start.Elapsed < TimeSpan.FromSeconds(20))
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(2);
            }
            if (!task.IsCompleted) throw new TimeoutException("工具窗口未完成操作。");
            task.GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
        }
        static T[] Controls<T>(Window w) where T : Control => w.GetLogicalDescendants().OfType<T>().ToArray();
        static Button Find(Window w, string label) => Controls<Button>(w).First(b => b.Content as string == label);
        static void Click(Window w, string label)
        {
            var button = Find(w, label);
            if (!button.IsEffectivelyEnabled) throw new InvalidOperationException($"按钮未启用　{label}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        try
        {
            owner.Show();
            var one = new NovelEntry { Title = "初遇", Content = "林落再接再励。\r\n林落与阿羽同行。" };
            var two = new NovelEntry { Title = "归途", Content = "一封信。" };
            var hero = new NovelEntry { Kind = "character", Title = "林落" };
            var book = new NovelProject { Title = "校验书稿", Entries = [one, two, hero] };
            var search = new SearchTool(book, "林落", true, (_, _, _) => throw new Exception("定位不应提交修改。"));
            _ = search.ShowDialog<bool>(owner);
            Drain(search.FindAsync());
            Check(Controls<ListBox>(search).Single().ItemCount == 1, "全书查找按正文字段合并");
            Click(search, "全不选");
            Check(!Find(search, "替换勾选项").IsEnabled, "取消勾选后禁用批量提交");
            Click(search, "全选");
            Click(search, "下一处");
            Click(search, "定位原文");
            Check(search.Destination?.Position(search.Occurrence) == one.Content.LastIndexOf("林落", StringComparison.Ordinal),
                "跨行查找定位到正确的第二处");
            NovelProject? replaced = null;
            BookSearch.UndoStep? undo = null;
            var replace = new SearchTool(book, "林落", true, (hits, text, index) =>
            {
                replaced = BookSearch.Replace(book, hits, text, index);
                undo = new BookSearch.UndoStep(replaced, hits);
                return Task.CompletedTask;
            });
            var replaceDone = replace.ShowDialog<bool>(owner);
            Drain(replace.FindAsync());
            Controls<TextBox>(replace).Single(c => c.Watermark?.StartsWith("替换为") == true).Text = "林生";
            Click(replace, "替换勾选项");
            Check(replaced == null, "批量替换先显示确认框，不提前提交");
            Click(replace.OwnedWindows.OfType<Window>().Single(), "取消");
            Check(replaced == null && replace.IsVisible, "取消替换不会修改书稿或关闭结果");
            Click(replace, "替换勾选项");
            Click(replace.OwnedWindows.OfType<Window>().Single(), "替换并保存");
            Drain(replaceDone);
            Check(replaced?.Entries[0].Content == one.Content.Replace("林落", "林生") &&
                replaced.Entries[2].Title == hero.Title, "默认替换所有正文，保留人设");
            Check(replaced != null && undo?.Apply(replaced).Entries[0].Content == one.Content,
                "撤销替换恢复所有原始匹配");
            var rules = TextToolFiles.Rules(root);
            var edit = new RulesTool(rules);
            _ = edit.ShowDialog<bool>(owner);
            Controls<TextBox>(edit).Single().Text = "再接再励=>再接再厉\n一封信";
            Click(edit, "保存词表");
            Check(TextTools.ParseRules(TextToolFiles.Rules(root).Text).Count == 2, "校对词表本机持久化");
            var proof = new ProofTool(book, one.Id, rules, (_, _, _) => throw new Exception("只读检查不应修改书稿。"));
            _ = proof.ShowDialog<bool>(owner);
            Drain(proof.ScanBook());
            Check(Controls<ListBox>(proof).Single().ItemCount == 2, "检查发现自定义敏感词和错词");
            Click(proof, "忽略本组");
            Check(Controls<ListBox>(proof).Single().ItemCount == 1, "忽略仅隐藏所选词组");
            Click(proof, "定位原文");
            Check(proof.Destination?.Id == two.Id, "校对跳转至命中章节");
            var aliases = TextToolFiles.Aliases(root, book.Id);
            aliases.Save(TextTools.SerializeAliases(new() { [hero.Id] = "阿羽" }));
            var stats = new CharacterTool(book, aliases);
            _ = stats.ShowDialog<bool>(owner);
            Drain(stats.CountAsync());
            Check(Controls<ListBox>(stats).Any(list => list.SelectedItem is CharacterCount { Total: 3 }), "人物统计包含本机别名");
            Click(stats, "定位首次提及");
            Check(stats.Destination?.Id == one.Id, "人物首次提及定位到正文");
            var goals = new GoalsTool(new WritingTotals { DailyGoal = 300, BookGoal = 5000 }, 101, new DateOnly(2026, 1, 1));
            _ = goals.ShowDialog<bool>(owner);
            Click(goals, "上个月");
            Click(goals, "下个月");
            Check(!Find(goals, "下个月").IsEnabled, "月度统计跨年且不可查看未来月份");
            Controls<TextBox>(goals)[0].Text = "-5";
            Check(!Find(goals, "保存目标").IsEnabled, "禁止负数写作目标");
            Controls<TextBox>(goals)[0].Text = "350";
            Click(goals, "保存目标");
            Check(goals.DailyGoal == 350 && goals.BookGoal == 5000, "修改日目标保留全书目标");
            NovelProject? saved = null;
            var planner = new PlannerTool(book, true, one.Id, null, draft => { saved = draft; return Task.CompletedTask; });
            _ = planner.ShowDialog<bool>(owner);
            Click(planner, "＋ 新建伏笔");
            Controls<TextBox>(planner).First(t => t.Watermark == "").Text = "密信";
            Click(planner, "保存伏笔");
            Check(saved != null && new StoryPlanner(saved, one.Id).Rows(true).Single().Source?.Id == one.Id,
                "新建伏笔关联当前章节");
            Check(!book.Entries.Any(e => e.Kind == "foreshadow"), "剧情编辑仅提交候选稿，不污染原稿");
            Click(planner, "定位");
            Check(planner.JumpId == one.Id, "伏笔回到埋设章节");
            var timeline = new PlannerTool(book, false, one.Id, null, draft => { saved = draft; return Task.CompletedTask; });
            _ = timeline.ShowDialog<bool>(owner);
            Click(timeline, "＋ 新建事件");
            Controls<TextBox>(timeline).First(t => t.Watermark == "").Text = "收到信件";
            Click(timeline, "保存事件");
            Check(saved != null && new StoryPlanner(saved, null).Rows(false).Single().Fields.Title == "收到信件", "时间线事件保存");
            timeline.Close();
            var conflict = new PlannerTool(book, false, one.Id, null, _ => throw new ConflictException("冲突"));
            _ = conflict.ShowDialog<bool>(owner);
            Click(conflict, "＋ 新建事件");
            var title = Controls<TextBox>(conflict).First(t => t.Watermark == "");
            title.Text = "未保存事件";
            Click(conflict, "保存事件");
            Check(title.Text == "未保存事件" && Find(conflict, "保存事件").IsEffectivelyEnabled &&
                Controls<TextBlock>(conflict).Any(t => t.Text == "冲突"), "剧情保存冲突保留输入，提示并允许重试");
            Click(conflict, "放弃修改");
            conflict.Close();
            using var store = new ProjectStore(Path.Combine(root, "历史稿.mozhou"));
            store.Save(book);
            one.Content = "一封密信。";
            store.Save(book);
            var comparison = new ComparisonTool(store, book, one.Id);
            _ = comparison.ShowDialog<bool>(owner);
            Drain(comparison.ReloadAsync());
            Click(comparison, "下一处");
            Check(Controls<ListBox>(comparison).Single().SelectedItem is ChapterLine { Changed: true },
                "读取历史并定位章节差异");
            Check(store.ListHistory().Count == 1 && store.Load().Entries[0].Content == one.Content,
                "对比不更改历史与正文");
            comparison.Close();
        }
        finally
        {
            owner.Close();
            Directory.Delete(root, recursive: true);
        }
    }
}
