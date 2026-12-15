using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class ContinuityWindowChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var book = new NovelProject { Entries = [
            new(){ Title="封港", Content="起雾了。", Summary="封航" },
            new(){ Title="归来", Content="渡船返回雾港。", Summary="初稿" },
            new(){ Kind="chapter-bin", Title="已删除", Content="不应使用" }
        ]};
        int calls=0;
        Func<string,CancellationToken,Task<string>> generate = (_,_) => { calls++; return Task.FromResult("摘要"); };
        Func<int,string,bool> save = (_,_) => throw new Exception("unexpected commit");
        var type=typeof(MainWindow).Assembly.GetType("Mozhou.Desktop.ContinuityWindow",true)!;
        var window=(Window)Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic,null,
            [new Continuity(book,book.Entries[1].Id),"test",generate,save],null)!;
        try
        {
            var target=(ComboBox)window.FindName("Target");
            var reference=(ComboBox)window.FindName("Reference");
            var original=(TextBox)window.FindName("Original");
            var draft=(TextBox)window.FindName("Draft");
            var templates=(ComboBox)window.FindName("Templates");
            check(target.Items.Count==2 && target.SelectedIndex==1 && reference.SelectedIndex==1 &&
                original.Text=="初稿","continuity starts on current chapter, excludes deleted entries");
            type.GetMethod("ExtractClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[window,new RoutedEventArgs()]);
            check(draft.Text==book.Entries[1].Content && calls==0 && book.Entries[1].Summary=="初稿",
                "local summary does not generate or write automatically");
            draft.Text="edited"; target.SelectedIndex=0;
            check(draft.Text=="" && original.Text=="封航" && !draft.CanUndo,"candidate cannot cross chapters via undo");
            target.SelectedIndex=1;
            check(draft.Text=="edited","per-chapter edited summary survives switching");
            templates.SelectedIndex=Continuity.SummaryTemplate;
            check(!reference.IsEnabled && !((CheckBox)window.FindName("Include")).IsEnabled && calls==0,
                "AI summary only uses the target and needs confirmation");
        }
        finally { window.Close(); }
    }
}
