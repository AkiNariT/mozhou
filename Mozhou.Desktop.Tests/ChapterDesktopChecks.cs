using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class ChapterDesktopChecks
{
    private static void Pump(Task task)
    {
        var frame=new DispatcherFrame();
        var timer = new DispatcherTimer {Interval=TimeSpan.FromSeconds(18)};
        timer.Tick += (_,_)=>frame.Continue=false;
        timer.Start();
        try
        {
            task.GetAwaiter().OnCompleted(()=>frame.Continue=false);
            if(!task.IsCompleted) Dispatcher.PushFrame(frame);
            if(!task.IsCompleted) throw new TimeoutException("chapter preview");
            task.GetAwaiter().GetResult();
        }
        finally { timer.Stop(); }
    }

    internal static void Run(Action<bool,string> check)
    {
        var file=Path.Combine(AppContext.BaseDirectory,"fixtures","chap-"+Guid.NewGuid().ToString("N")[..10]+".mozhou");
        using var store=new ProjectStore(file);
        var p=new NovelProject {Entries=[
            new NovelEntry { Id="A",Title="初见",Content="清晨\r\n雾港"},
            new NovelEntry { Id="N",Kind="note",Title="笔记"},
            new NovelEntry { Id="B",Title="次日",Content="桥头"},
            new NovelEntry { Id="C",Title="回信",Content="书信"}
        ]};
        StoryPlanner.Save(p,true,null,new StoryFields("戒指",Source:"A",Due:"B"));
        store.Save(p); p.Entries[0].Title="重逢"; store.Save(p);
        p.Entries[0].Content="入夜\r\n雾港"; store.Save(p);
        var w=new MainWindow(null);
        object? Call(string name,params object[] args)=>typeof(MainWindow).GetMethod(name, BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(w,args);
        try
        {
            Call("OpenFolder",file);
            check(w.ProjectMenu.ContextMenu.Items.OfType<MenuItem>().Any(i=>i.Header.ToString()!.Contains("章节历史")) &&
                  w.EntryList.AllowDrop,"chapter history and drag targets are reachable");
            var projectCommands=w.ProjectMenu.ContextMenu.Items.OfType<MenuItem>().Select(i=>i.Header.ToString()).ToHashSet();
            var writingCommands=w.WritingTools.ContextMenu.Items.OfType<MenuItem>().Select(i=>i.Header.ToString()).ToHashSet();
            check(projectCommands.IsSupersetOf(["导入 Word / EPUB…","导出正文 Word…","导出正文 EPUB…"]) &&
                writingCommands.IsSupersetOf(["敏感词与错别字检查…","人物出场统计…","模型与 API 设置…"]),
                "publication, text tools and provider configuration are wired to the main window");
            var history=store.ListHistory();
            var view=new ChapterComparisonWindow(store,p,"A");
            try
            {
                Pump(view.ReloadAsync());
                check(view.FromVersion.Items.Count==3 && view.ToVersion.SelectedIndex==0 &&
                      view.Chapter.SelectedItem is ChapterPair { Id:"A" } && view.Rows.Items.Count==2,
                    "side-by-side chapter view defaults to the current chapter and last archive");
                var host=(FrameworkElement)view.Content;
                var size=new Size(908,560);
                host.Measure(size);host.Arrange(new Rect(size));host.UpdateLayout();
                check(view.Rows.ActualHeight>150 && view.Rows.ActualWidth>650,
                    "comparison leaves enough room for both versions on small screens");
                view.OnlyChanges.IsChecked=true;
                view.DisplayRows();
                check(view.Rows.Items.Count==1 && view.Rows.Items[0] is ChapterLine { OldMark:"清晨",NewMark:"入夜" },
                    "show changes only retains the original and new fragments");
                view.FromVersion.SelectedIndex=2;
                view.ToVersion.SelectedIndex=1;
                Pump(view.ReloadAsync());
                check(view.Rows.Items.Count==1 && view.Rows.Items[0] is ChapterLine { Field:"章名" },
                    "comparison also works between two earlier snapshots");
                view.ToVersion.SelectedIndex=2;Pump(view.ReloadAsync());
                check(view.Rows.Items.Count==0 && view.Summary.Text.Contains("相同"),"same version is not a change");
                var previous=view.ReloadAsync();
                view.ToVersion.SelectedIndex=0;
                Pump(Task.WhenAll(previous,view.ReloadAsync()));
                check(view.Rows.Items.Count==2 && view.Rows.Items.OfType<ChapterLine>().Any(line=>line.NewMark=="入夜"),
                    "changing versions discards a superseded history preview");
                check(history.SequenceEqual(store.ListHistory()) && store.Load().Entries[0].Title=="重逢",
                    "comparison never creates a new save or restores a version");
            }
            finally {view.Close();}
            check(ChapterDropPlan.After(38,60) && !ChapterDropPlan.After(8,60),"drop marker follows the top and bottom halves of a row");
            var layout=(FrameworkElement)w.Content;
            var available=new Size(1260,756);
            layout.Measure(available);layout.Arrange(new Rect(available));layout.UpdateLayout();
            var row=(ListBoxItem)w.EntryList.ItemContainerGenerator.ContainerFromIndex(1);
            var above=w.ChapterTarget(row.TranslatePoint(new Point(12,6),w.EntryList));
            var below=w.ChapterTarget(row.TranslatePoint(new Point(12,row.ActualHeight-6),w.EntryList));
            check(above is {TargetId:"B",InsertAfter:false} && below is {TargetId:"B",InsertAfter:true} &&
                below.Value.Y>above.Value.Y,"actual WPF list hit testing distinguishes the two insertion edges of a chapter");
            var gap=w.ChapterTarget(row.TranslatePoint(new Point(12,-1),w.EntryList));
            check(gap is {TargetId:"A",InsertAfter:true} or {TargetId:"B",InsertAfter:false},
                "the gap between chapter cards accepts a drop at the visible insertion rule");
            check(!w.MoveChapter("A","B",false) && store.ListHistory().Count==2,"a no-op drop does not generate a backup");
            w.SearchBox.Text="重逢";
            check(!w.MoveChapter("A","C",true) && !w.EntryList.AllowDrop,"search results cannot reorder hidden chapters");
            w.SearchBox.Clear();
            w.ContentBox.Text="最后一笔";
            check(w.MoveChapter("A","C",true) && string.Concat(store.Load().Entries.Select(e=>e.Id).Take(4))=="BNCA" &&
                  w.EntryList.SelectedItem is NovelEntry { Id:"A" } && w.ContentBox.Text=="最后一笔",
                "drop flushes the draft and selects the moved chapter without rearranging notes");
            check(w.ForeshadowReminder.Text.Contains("检查") && store.Load().Entries[3].Content=="最后一笔",
                "a moved foreshadow source is preserved and its invalid chapter ordering is flagged");
            check(w.MoveChapter("A","B",false) && store.Load().Entries[0].Id=="A","dragging upward persists the expected order");
            w.ContentBox.Text="再接再励，再接再励。";
            Call("Flush");
            var fix=TextTools.Proofread(store.Load(),TextTools.ParseRules(TextTools.DefaultRules),null,CancellationToken.None).Single();
            check(w.ReplaceMatches([fix.Hit],fix.Suggestion,1) && store.Load().Entries[0].Content=="再接再励，再接再厉。",
                "applying a proofreader hit writes only the chosen occurrence");
            check(w.UndoLastReplace() && w.ContentBox.Text=="再接再励，再接再励。","proofreader changes can be undone from the shared tool menu");
            var external=store.Load();external.Title="其他窗口";store.Save(external);
            check(!w.MoveChapter("A","C",true) && store.Load().Title=="其他窗口" && w.EntryList.Items[0] is NovelEntry {Id:"A"},
                "a stale drag never overwrites an external revision or publishes a changed order");
        }
        finally {w.Close();}
    }
}
