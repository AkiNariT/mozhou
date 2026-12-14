using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class HistoryRestoreChecks
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static void Run(Action<bool, string> check)
    {
        var stamp = new DateTimeOffset(2026, 12, 14, 1, 12, 34, 123, TimeSpan.Zero);
        check(Dialogs.HistoryLabel("backups/project-20261214-011234-1234567-abcdef.json") == stamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
            && Dialogs.HistoryLabel("backups/project-旧稿.json") == "project-旧稿.json", "history shows local archive times and preserves legacy labels");
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "h-" + Guid.NewGuid().ToString("N")[..12])).FullName;
        foreach (var format in new[] { "history.mozhou", "legacy" })
            CheckRecovery(Path.Combine(root, format), (ok, message) => check(ok, $"{format} {message}"));
    }

    private static void CheckRecovery(string path, Action<bool, string> check)
    {
        using var disk = new ProjectStore(path);
        var book = new NovelProject { Title = "旧书名", Entries = [
            new NovelEntry { Title = "第一章", Content = "旧章节" + new string('雾', 5000) },
            new NovelEntry { Kind = "character", Title = "旧人物" }
        ] };
        disk.Save(book);
        book.Title = "新书名"; book.Entries[0].Content = "新章节"; book.Entries[1].Title = "新人物";
        disk.Save(book);
        disk.SaveChat("[{\"Role\":\"user\",\"Text\":\"保留聊天\"}]"u8.ToArray());
        var w = new MainWindow(null);
        T Widget<T>(string name) => (T)w.FindName(name);
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, Flags)!.Invoke(w, args);
        var content = Widget<TextBox>("ContentBox");
        var query = Widget<TextBox>("SearchBox");
        try
        {
            Call("OpenFolder", path);
            var menu = (w.FindName("ProjectMenu") as Button)?.ContextMenu;
            var commands = menu?.Items.OfType<MenuItem>().Select(item => item.Header as string).ToList();
            check(commands != null && commands.Contains("恢复历史版本…") && commands.Contains("恢复上一次保存"),
                "history picker complements the separate previous-save command");
            string? original = null;
            w.RestoreFromHistory(names => { original = names.Single(); return null; });
            check(original != null && content.Text == "新章节" && disk.Load().Title == "新书名", "canceling history selection leaves the current version active");
            query.Text = "新章节";
            content.Text = "新章节修改中";
            Call("BeginAutoSave");
            content.Text = "最后一次输入";
            var savedBeforeChoice = false;
            w.RestoreFromHistory(names =>
            {
                savedBeforeChoice = names.Count == 3 && names[^1] == original && disk.Load().Entries[0].Content == "最后一次输入";
                return names[^1];
            });
            check(savedBeforeChoice, "the picker sees all snapshots after a pending autosave and the newest edit have committed");
            check(query.Text == "" && content.Text.StartsWith("旧章节") && !content.CanUndo && Widget<TextBlock>("ProjectTitle").Text == "旧书名",
                "history recovery resets stale search and undo and rebinds the restored manuscript");
            check(disk.Load().Title == "旧书名" && System.Text.Encoding.UTF8.GetString(disk.ReadChat()!).Contains("保留聊天"),
                "selected history persists with the current chat");
            Widget<Panel>("NavStack").Children.OfType<Button>().Single(x => Equals(x.Tag, "graph")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.RestoreFromHistory(names => names[0]);
            check(Widget<ComboBox>("GraphFocus").Items.OfType<NovelEntry>().Single().Title == "新人物"
                && disk.Load().Entries[0].Content == "最后一次输入", "the saved pre-recovery draft can be restored while viewing the graph");
            Widget<Panel>("NavStack").Children.OfType<Button>().Single(x => Equals(x.Tag, "chapter")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            content.Text = "输入后立即恢复";
            w.RestorePreviousAfterSave(() => disk.Load().Entries[0].Content == "输入后立即恢复");
            check(content.Text == "最后一次输入", "previous-save command commits the last keystroke before choosing a version");
            content.Select(1, 2);
            var previousHistory = disk.ListHistory();
            w.RestorePreviousAfterSave(() => true);
            check(content.SelectionStart == 1 && content.SelectionLength == 2 && disk.ListHistory().SequenceEqual(previousHistory),
                "repeating a restore leaves history and the current selection in place");
            w.RestoreFromHistory(names => names[0]);
            check(content.Text == "输入后立即恢复", "newest archive recovers text typed before autosave started");
        }
        finally { w.Close(); }
    }
}
