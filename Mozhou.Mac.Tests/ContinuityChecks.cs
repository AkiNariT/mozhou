using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Mozhou.Core;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static void ContinuityChecks()
    {
        var owner = new Window { Width=1024, Height=750 };
        var book = new NovelProject { Entries=[
            new(){ Title="渡口", Content="2025年2月30日，河上起雾。" },
            new(){ Title="重逢", Content="林桥走进旧书店。", Summary="初稿" },
            new(){ Kind="memory", Content="不要发送。"}
        ]};
        int hits = 0;
        string? sent = null;
        NovelProject? saved = null;
        var review = new Continuity(book,book.Entries[1].Id);
        var tool = new ContinuityTool(review,"https://example.invalid",
            (prompt,_) => { hits++; sent=prompt; return Task.FromResult("林桥重回旧书店。"); },
            (i, draft) => { saved=review.ApplySummary(book,i,draft); return Task.CompletedTask; });
        static T[] All<T>(Window window) where T:Control => window.GetLogicalDescendants().OfType<T>().ToArray();
        static void Click(Window window,string label)
        {
            var button = All<Button>(window).Single(b => b.Content as string==label);
            if (!button.IsEffectivelyEnabled) throw new InvalidOperationException(label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static Window Dialog(Window window) => window.OwnedWindows.OfType<Window>().Single();
        try
        {
            owner.Show();
            var result = tool.ShowDialog<bool>(owner);
            Wait(tool.ScanBook());
            Check(hits==0 && All<TextBox>(tool).Any(e=>e.IsReadOnly && e.Text?.Contains("2月30日")==true),
                "剧情核对 · 本地检查无需联网");
            Click(tool,"预览 AI 请求…");
            Until(()=>tool.OwnedWindows.Any());
            var preview = Dialog(tool);
            string text = All<TextBox>(preview).Single().Text!;
            Check(hits==0 && text.Contains("起雾") && text.Contains("林桥") && !text.Contains("不要发送") &&
                All<TextBlock>(preview).Any(e=>e.Text?.Contains("example.invalid")==true), "剧情核对 · 指定两章与目的地址，记忆不外发");
            Click(preview,"取消");
            Until(()=>!tool.OwnedWindows.Any());
            Click(tool,"本地提取摘要");
            Check(hits==0 && All<TextBox>(tool).Any(t=>!t.IsReadOnly && t.Text==book.Entries[1].Content),"剧情核对 · 取消发送后可以本地摘句");
            All<ComboBox>(tool).Single(c=>Equals(c.SelectedItem,"前后剧情矛盾")).SelectedIndex=Continuity.SummaryTemplate;
            Click(tool,"预览 AI 请求…");
            Until(()=>tool.OwnedWindows.Any());
            preview=Dialog(tool);
            text=All<TextBox>(preview).Single().Text!;
            Click(preview,"确认发送");
            Until(()=>hits==1 && All<TextBox>(tool).Any(t=>t.Text=="林桥重回旧书店。"));
            Check(text==sent && !text.Contains("起雾") && saved==null,"剧情核对 · 摘要仅发送本章且内容与预览相同");
            Click(tool,"写入候选摘要…");
            Until(()=>tool.OwnedWindows.Any());
            Check(saved==null, "剧情核对 · 作者确认之前未写入");
            Click(Dialog(tool),"确认写入");
            Wait(result);
            Check(saved?.Entries[1].Summary=="林桥重回旧书店。" && saved.Entries[1].Content==book.Entries[1].Content &&
                book.Entries[1].Summary=="初稿", "剧情核对 · 只写入目标章节摘要");
        }
        finally { if(tool.IsVisible)tool.Close(); owner.Close(); }
    }
}
