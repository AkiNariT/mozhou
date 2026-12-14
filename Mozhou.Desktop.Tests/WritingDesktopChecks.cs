using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class WritingDesktopChecks
{
    static void Await(Task task)
    {
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        timeout.Tick += (_,_) => frame.Continue = false;
        timeout.Start();
        try
        {
            task.GetAwaiter().OnCompleted(() => frame.Continue = false);
            if (!task.IsCompleted) Dispatcher.PushFrame(frame);
            if (!task.IsCompleted) throw new TimeoutException("search");
            task.GetAwaiter().GetResult();
        }
        finally { timeout.Stop(); }
    }
    internal static void Run(Action<bool,string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"fixtures","writing-" + Guid.NewGuid().ToString("N")[..9])).FullName;
        var path = Path.Combine(root,"before.mozhou");
        using var writer = new ProjectStore(path);
        var project = new NovelProject { Entries = [
            new NovelEntry { Title="初见", Content="霁月升起。霁月。" },
            new NovelEntry { Title="次日", Content="霁月" },
            new NovelEntry { Title="旧事", Kind="memory", Content="霁月是信物" }
        ] };
        writer.Save(project);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var ledger = new WritingLedger(SettingsStore.DataRoot, path, project.Id);
        var day = DateOnly.FromDateTime(DateTime.Now);
        ledger.Update([], 4, 500);
        var w = new MainWindow(null);
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(w,args);
        NovelProject Live() => (NovelProject)typeof(MainWindow).GetField("_project",flags)!.GetValue(w)!;
        try
        {
            Call("OpenFolder", path);
            check(w.WritingTools.ContextMenu.Items.OfType<MenuItem>().Count() >= 9 && w.NavStack.Children.OfType<Button>().Any(x => Equals(x.Tag,"memory")),
                "writing tools and memory section are reachable from the editor");
            var doc = (FrameworkElement)w.Content;
            var size = new Size(1180,680);
            doc.Measure(size); doc.Arrange(new Rect(size)); doc.UpdateLayout();
            check(w.ContentBox.ActualHeight >= 98 && w.ChatScroll.ActualHeight > 32 &&
                w.ForeshadowReminder.Parent != null, "editor, chat and writing navigation remain available in short windows");
            check(w.DailyWords.Text.Contains("0") && w.GoalCaption.Text.Contains("4"),"opening a novel does not count existing text");
            w.ContentBox.AppendText("夜雾");
            Call("BeginAutoSave");
            w.ContentBox.AppendText("来临");
            check((bool)Call("Flush")! && ledger.Read().Net(day) == 4 && w.GoalProgress.Value == 100,
                "daily progress includes overlapping autosaves exactly once");
            w.ContentBox.Text = w.ContentBox.Text[..^1];
            w.TitleBox.Text = "新章节标题";
            check((bool)Call("Flush")! && ledger.Read().Net(day) == 3,"deletion subtracts without counting title changes");
            w.NavigateToForTest(project.Entries[2].Id);
            w.ContentBox.Text += "附加说明";
            check((bool)Call("Flush")! && ledger.Read().Net(day) == 3,"memory editing excluded from chapter statistics");
            var goal = new WritingGoalsWindow(ledger.Read(), 50, day);
            try
            {
                check(goal.DailyRows.Children.Count == day.Day && goal.TodayBar.Value == 75 && goal.BookBar.Value == 10,"goals dialog shows daily history and both targets");
                goal.DailyBox.Text = "无效";
                check(!goal.ConfirmButton.IsEnabled,"invalid goal is not accepted");
                goal.DailyBox.Text = "0";
                check(goal.ConfirmButton.IsEnabled && goal.Daily == 0 && goal.TodayBar.Value == 0,"zero disables goal");
            }
            finally { goal.Close(); }
            var dialog = new BookSearchWindow(Live().CreateSaveSnapshot(), "霁月");
            try
            {
                Await(dialog.SearchAsync());
                check(dialog.Results.Items.Count == 2 && dialog.Summary.Text.Contains("3"), "search dialog finds every chapter despite memory selection");
                dialog.Step(1); dialog.Replacement.Text = "明月";
                check(dialog.Preview.Text.Contains("【明月】") && dialog.Occurrence == 1, "individual result previews the next replacement");
                dialog.Area.SelectedIndex = 1;
                check(dialog.Results.Items.Count == 0 && !dialog.ApplyButton.IsEnabled,"changing scope invalidates preview");
                Await(dialog.SearchAsync());
                check(dialog.Results.Items.Count == 3,"all-fields mode includes long-term memories");
                var oldSearch = dialog.SearchAsync();
                dialog.Area.SelectedIndex = 0;
                dialog.Query.Text = "升起";
                Await(Task.WhenAll(oldSearch, dialog.SearchAsync()));
                check(dialog.Results.Items.Count == 1 && dialog.Original.Text.Contains("【升起】"),
                    "a superseded query cannot replace results after switching scope");
                dialog.Query.Text = "not present"; Await(dialog.SearchAsync());
                check(!dialog.GoButton.IsEnabled && !dialog.ApplyButton.IsEnabled,"no match disables edits and navigation");
            }
            finally { dialog.Close(); }
            var hits = BookSearch.Find(Live(),"霁月", SearchArea.Prose,false);
            w.RevealHit(hits.First(),1);
            check(w.ContentBox.SelectedText == "霁月" && w.ContentBox.SelectionStart == 5, "search highlights the requested occurrence");
            check(w.ReplaceMatches(hits,"星") && writer.Load().Entries[1].Content == "星" && !w.ContentBox.Text.Contains("霁月"),
                "replacement saved and visible immediately");
            check(ledger.Read().Net(day) == 3 && writer.Load().Entries[2].Content.StartsWith("霁月"), "batch tools do not inflate goals or edit excluded memory");
            w.TitleBox.Text = "标题保留";
            check(w.UndoLastReplace() && writer.Load().Entries[0].Title == "标题保留" && writer.Load().Entries[1].Content == "霁月",
                "undo restores changed fields and keeps unrelated typing");
            check(!w.UndoLastReplace(), "undo consumes one replacement");
            check(!w.ReplaceMatches(hits, "霁月") && !w.UndoLastReplace(), "unchanged replacements do not create an undo step");
            var stale = BookSearch.Find(Live(),"霁月",SearchArea.Prose,false);
            var outside = writer.Load(); outside.Title = "其他窗口"; writer.Save(outside);
            check(!w.ReplaceMatches(stale,"外部") && writer.Load().Title == "其他窗口" && w.ContentBox.Text.StartsWith("霁月"),
                "external edit blocks the entire batch without publishing the staged draft");
            Call("OpenFolder",path);
            check(w.GoalCaption.Text.Contains("1") && ledger.Read().Net(day) == 3,"reopening restores daily progress");
            w.ContentBox.AppendText("舟");
            using (var locked = File.Open(ledger.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                check((bool)Call("Flush")! && writer.Load().Entries[0].Content.EndsWith("舟") && w.GoalCaption.Text.Contains("未同步"),
                    "a busy statistics file never blocks saving manuscript text");
            check((bool)Call("Flush")! && (bool)Call("Flush")! && ledger.Read().Net(day) == 4 && w.GoalProgress.Value == 100,
                "pending statistics retry after lock release without requiring another edit or counting twice");
            using (var locked = File.Open(ledger.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                w.ContentBox.AppendText("新增");
                Call("BeginAutoSave");
                w.ContentBox.AppendText("字");
                check((bool)Call("TryShowBookshelf")! && writer.Load().Entries[0].Content.EndsWith("新增字"),
                    "blocked statistics do not prevent returning to the shelf after overlapping saves");
            }
            Call("OpenFolder", path);
            check((bool)Call("Flush")! && ledger.Read().Net(day) == 7, "reopening after a locked shelf transition recovers statistics exactly once");
            using (var locked = File.Open(ledger.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                w.ContentBox.Text = w.ContentBox.Text[..^1];
                w.Close();
            }
            w = new MainWindow(null);
            Call("OpenFolder", path);
            Call("OpenFolder", path);
            check(ledger.Read().Net(day) == 6 && w.DailyWords.Text.Contains("6"),
                "statistics survive closing while locked and do not repeat on a second reopen");
        }
        finally { w.Close(); }
    }
    private static void NavigateToForTest(this MainWindow window,string id)
        => typeof(MainWindow).GetMethod("NavigateToEntry", BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[id]);
}
