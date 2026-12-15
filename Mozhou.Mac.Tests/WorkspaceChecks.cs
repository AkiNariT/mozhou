using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Mozhou.Core;
using System.Reflection;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static void SustainedTyping(string root)
    {
        var file=Path.Combine(root,"连续写作.mozhou");
        var project=ProjectContent.CreateDemo();
        using(var create=new ProjectStore(file))create.Save(project);
        var window=new MainWindow(root);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        Task Call(string name,params object[] args)=>(Task)typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args)!;
        T Field<T>(string key)=>(T)typeof(MainWindow).GetField(key,flags)!.GetValue(window)!;
        window.Show();
        Wait(Call("OpenPath",file,false));
        var editor=Field<TextBox>("_editor");
        var guard=Field<ProjectStore>("_store").Protection!;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(clock.Elapsed.TotalSeconds<24 && !guard.HasDraft)
        {
            editor.Text+="续";
            using var delay=new CancellationTokenSource(170);
            Dispatcher.UIThread.MainLoop(delay.Token);
        }
        Check(guard.HasDraft && Field<bool>("_dirty"),"连续输入期间能独立保留文字草稿");
        var rescue=Path.Combine(root,"恢复检查.mozhou");
        guard.Items().First(x=>x.IsDraft).Recover(rescue);
        using(var recovered=new ProjectStore(rescue))
            Check(recovered.Load().Entries[0].Content.EndsWith("续"),"连续输入的草稿可独立恢复");
        Wait(Call("FlushAsync"));
        Check(!guard.HasDraft && guard.Items().Any(x=>!x.IsDraft),"成功保存后移除临时草稿并保留独立备份");
        Wait(Call("ToggleTypewriter"));
        Check(Field<bool>("_typewriter"),"打字机模式可开启");
        Wait(Call("ToggleTypewriter"));
        var settings=Call("ShortcutDialog");
        Until(()=>window.OwnedWindows.Any());
        var dialog=window.OwnedWindows.OfType<Window>().Single();
        var key=dialog.GetLogicalDescendants().OfType<ComboBox>().First();
        key.SelectedIndex=Array.IndexOf(WritingBindings.Keys,"K");
        dialog.GetLogicalDescendants().OfType<Button>().First(b=>b.Content as string=="保存")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(settings);
        Check(WritingBindings.Load(root).Get(0)=="K","自定义快捷键可保存");
        Wait(Call("BackToShelf"));
        window.Close();Until(()=>!window.IsVisible);
    }

    static void WorkspaceChecks(string root)
    {
        var file = Path.Combine(root, "workspace.mozhou");
        var p = ProjectContent.CreateDemo();
        p.Entries.Add(new NovelEntry { Title = "重逢", Group = "第二卷", Content = "雾里来的人。" });
        using (var store = new ProjectStore(file)) store.Save(p);
        var w = new MainWindow(root);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        T Field<T>(string n) => (T)typeof(MainWindow).GetField(n, flags)!.GetValue(w)!;
        object? Call(string n, params object[] args) => typeof(MainWindow).GetMethod(n, flags)!.Invoke(w, args);
        void Open() => Wait((Task)Call("OpenPath", file, false)!);
        var list = Field<ListBox>("_entries");
        var editor = Field<TextBox>("_editor");
        w.Show(); Open();
        list.SelectedIndex = 1;
        editor.CaretIndex = 4;
        Call("Section", "character"); Call("Section","chapter");
        Check(list.SelectedIndex == 1 && editor.CaretIndex == 4, "查人设后恢复章节和光标");
        Wait((Task)Call("BackToShelf")!); Open();
        Check(list.SelectedIndex == 1 && editor.CaretIndex == 4, "重开书稿恢复章节和光标");
        list.SelectedIndex = 0;
        var tab = w.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "重逢");
        tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(list.SelectedIndex == 1 && editor.CaretIndex == 4, "工作区标签切换恢复光标");
        var del = (Task)Call("DeleteEntry")!;
        Until(()=>w.OwnedWindows.Any());
        w.OwnedWindows.OfType<Window>().Single().GetLogicalDescendants().OfType<Button>()
            .Single(b=>b.Content as string=="继续").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(del);
        using (var store = new ProjectStore(file))
            Check(store.Load().Entries.Last().Kind == "chapter-bin" && list.ItemCount == 1, "删除章节移入回收站");
        var restore = (Task)Call("OpenChapterTree",true)!;
        Until(()=>w.OwnedWindows.Any());
        w.OwnedWindows.OfType<Window>().Single().GetLogicalDescendants().OfType<Button>()
            .Single(b=>b.Content as string=="恢复本章").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(restore);
        Check(editor.Text == "雾里来的人。" && list.ItemCount == 2, "单章恢复不回退其他章节");
        w.Close(); Until(()=>!w.IsVisible);
    }
}
