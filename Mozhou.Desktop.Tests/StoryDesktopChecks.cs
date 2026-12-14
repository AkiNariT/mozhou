using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class StoryDesktopChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var p = new NovelProject { Entries = [
            new NovelEntry { Id = "a", Kind = "chapter", Title = "起" },
            new NovelEntry { Id = "b", Kind = "chapter", Title = "承" }
        ] };
        bool permit = false;
        bool Commit(NovelProject candidate)
        {
            if (!permit) return false;
            p = candidate; return true;
        }
        var window = new StoryPlannerWindow(p, true, "a", null, Commit);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(window.NewItem);
        window.TitleBox.Text = "旧钥匙";
        window.DueChapter.SelectedIndex = 2;
        Click(window.SaveItem);
        check(p.Entries.Count == 2 && window.TitleBox.Text == "旧钥匙" && window.SaveItem.IsEnabled,
            "story save failure retains pending form without publishing the draft");
        permit = true;
        Click(window.SaveItem);
        check(p.Entries.Count == 3 && new StoryPlanner(p, "b").Rows(true).Single().State == StoryState.Due,
            "story editor saves the current chapter and selected target");
        window.Close();

        var id = p.Entries.Last().Id;
        var main = new MainWindow(null);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        string Reminder(int chapter)
        {
            typeof(MainWindow).GetField("_project", flags)!.SetValue(main, p);
            typeof(MainWindow).GetField("_selected", flags)!.SetValue(main, p.Entries[chapter]);
            typeof(MainWindow).GetMethod("UpdateForeshadowReminder", flags)!.Invoke(main, null);
            return main.ForeshadowReminder.Text;
        }
        check(Reminder(0) == "待回收 1 条" && Reminder(1).Contains("本章 1"),
            "story navigation displays due clues at the target chapter");
        p.Entries.Add(new NovelEntry { Id = "c", Kind = "chapter", Title = "转" });
        check(Reminder(3).Contains("逾期 1"), "story navigation warns about overdue clues after the target chapter");
        var list = new StoryPlannerWindow(p, true, "b", id, Commit);
        check(list.TitleBox.Text == "旧钥匙" && list.GoSource.IsEnabled && list.GoDue.IsEnabled,
            "story search deep link selects the clue and enables both chapter jumps");
        list.Resolved.IsChecked = true;
        Click(list.SaveItem);
        check(new StoryPlanner(p, "b").Rows(true).Single().Paid?.Id == "b", "story payoff stores current chapter when marked resolved");
        check(Reminder(3) == "已全部回收", "story navigation clears the due warning after payoff");
        main.Close();
        list.TitleBox.Text = "未保存";
        Click(list.Discard);
        check(list.TitleBox.Text == "旧钥匙" && p.Entries.Single(x => x.Id == id).Title == "旧钥匙", "story cancel preserves the committed clue");
        Click(list.GoSource);
        check(list.JumpId == "a", "story jumps select the source chapter by ID");

        var time = new StoryPlannerWindow(p, false, null, null, Commit);
        Click(time.NewItem);
        time.TitleBox.Text = "靠岸";
        time.GroupBox.Text = "天元五年 · 春";
        time.SourceChapter.SelectedIndex = 2;
        Click(time.SaveItem);
        check(new StoryPlanner(p, null).Rows(false).Single().Source?.Id == "b" && time.TitleBox.Text == "靠岸",
            "timeline event editor accepts a free-form date and chapter");
        time.Search.Text = "无关";
        check(time.Records.Items.Count == 0 && !time.GoSource.IsEnabled, "story filtering clears stale chapter jumps");
        time.Close();
    }
}
