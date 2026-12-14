using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class TextToolsDesktopChecks
{
    private static void Wait(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            timer.Tick += (_, _) => frame.Continue = false;
            task.GetAwaiter().OnCompleted(() => frame.Continue = false);
            timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
            if (!task.IsCompleted) throw new TimeoutException("text tools");
        }
        task.GetAwaiter().GetResult();
    }
    internal static void Run(Action<bool,string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "tt-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        var p = new NovelProject { Entries = [
            new NovelEntry { Title = "上", Content = "阿青。再接再励，再接再励。" },
            new NovelEntry { Title = "下", Content = "小青。家庭住址" },
            new NovelEntry { Id = "a", Kind = "character", Title = "阿青" }
        ] };
        var rules = TextToolFiles.Rules(root);
        var proof = new ProofreadWindow(p, p.Entries[0].Id, rules, (hit, fix, index) => BookSearch.Replace(p, [hit], fix, index));
        try
        {
            Wait(proof.ScanAsync());
            check(proof.Results.Items.Count == 2 && proof.Replacement.Text == "再接再厉", "proofreading displays suggestions and sensitive-word groups");
            proof.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(proof.Index == 1 && proof.Excerpt.Text.Contains("再接再励，【再接再励】"), "proofreading selects the next original occurrence");
            proof.Ignore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(proof.Results.Items.Count == 1 && !proof.Fix.IsEnabled && p.Entries[0].Content.EndsWith("再接再励。"), "ignoring a group leaves the manuscript untouched");
            var dialog = new ProofRulesWindow(rules);
            dialog.Editor.Text = "错误=>正确";
            check(dialog.Editor.Text.Contains("正确") && TextToolFiles.Rules(root).Text == rules.Text, "word-list changes are staged until confirmed");
            dialog.Close();
        }
        finally { proof.Close(); }
        var stats = new CharacterStatsWindow(p, TextToolFiles.Aliases(root, p.Id));
        try
        {
            Wait(stats.ScanAsync());
            check(stats.People.Items.Count == 1 && stats.Chapters.Items.Count == 1, "character dashboard groups mentions by chapter");
            stats.Aliases.Text = "小青";
            Wait(stats.SaveAliasesAsync());
            check(stats.Chapters.Items.Count == 2 && TextTools.ParseAliases(TextToolFiles.Aliases(root,p.Id).Text)["a"] == "小青", "saved aliases recompute the chapter list");
            stats.Chapters.SelectedIndex = 1;
            check(((MentionChapter)stats.Chapters.SelectedItem).Hit.Query == "小青", "the selected chapter maps to the matched alias for navigation");
        }
        finally { stats.Close(); }
    }
}
