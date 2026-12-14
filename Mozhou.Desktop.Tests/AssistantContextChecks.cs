using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Mozhou.Codex;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class AssistantContextChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var window = new MainWindow(null);
        FieldInfo Field(string name) => typeof(MainWindow).GetField(name, flags)!;
        T Control<T>(string name) => (T)window.FindName(name);
        var history = (List<ChatRecord>)Field("_chat").GetValue(window)!;
        var request = typeof(MainWindow).GetMethod("BuildRequest", flags)!;
        string Build(string task) => (string)request.Invoke(window, [task])!;
        var longTask = new string('字', 3999) + "🌊unsent-tail";
        var first = Build(longTask);
        check(!first.Contains("unsent-tail") && first.Contains("截断"), "first request clips an oversized instruction visibly");

        // Legacy records kept the raw user input and marked even failed prompts complete.
        history.AddRange([
            new ChatRecord { Text = longTask },
            new ChatRecord { Role = "assistant", Text = "previous reply" },
            new ChatRecord { Text = "cancelled-task" },
            new ChatRecord { Role = "assistant", Text = "partial", Complete = false },
            new ChatRecord { Text = "orphan-task" }
        ]);
        var next = Build("follow-up");
        check(next.Contains("previous reply") && next.Contains("字字") && !next.Contains("unsent-tail"), "legacy history reuses only the actual instruction prefix");
        check(!next.Contains("cancelled-task") && !next.Contains("partial") && !next.Contains("orphan-task"), "cancelled and dangling user requests stay local");
        check(!Build(longTask).Contains("unsent-tail"), "follow-up instruction uses the same length limit as the first request");
        check(history[0].Text == longTask, "context trimming preserves the local full text");

        var chapter = new NovelEntry { Title = "渡口", Content = "opening" + string.Concat(Enumerable.Repeat("🌊", 20000)) + "chapter-end" };
        Field("_selected").SetValue(window, chapter);
        history.Clear();
        history.AddRange([
            new ChatRecord { Text = "previous" },
            new ChatRecord { Role = "assistant", Text = new string('答', 40000) + "latest-answer" }
        ]);
        var continuation = Build("请接着本章续写");
        check(continuation.Contains("chapter-end") && continuation.Contains("截断") && continuation.Contains("请接着本章续写"), "long continuation keeps the chapter ending and the current task");
        check(continuation.Length <= 24000 && continuation.Contains("latest-answer"), "chapter, transcript and instruction share a single request budget");
        check(!continuation.Contains('\uFFFD') && Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(continuation)) == continuation, "trimming never splits surrogate pairs");
        check(Build("润色开头").Contains("opening"), "ordinary prose editing still receives the chapter opening");

        // A connection lost before generation must not be re-enabled by the completion handler.
        history.Clear();
        var dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "chat-" + Guid.NewGuid().ToString("N"));
        using var store = new ProjectStore(dir);
        store.Save(new NovelProject());
        var client = new CodexClient("never-started-test-fixture.exe", dir);
        try
        {
            Field("_store").SetValue(window, store);
            Field("_codex").SetValue(window, client);
            var send = Control<Button>("SendButton");
            var models = Control<ComboBox>("ModelPicker");
            models.ItemsSource = new[] { new CodexModel("fixture", "Fixture", true) };
            models.IsEnabled = send.IsEnabled = true;
            models.SelectedIndex = 0;
            var status = Control<TextBlock>("ConnectionStatus");
            status.Text = "connected";
            Control<TextBox>("PromptBox").Text = "unsuccessful-task";
            typeof(MainWindow).GetMethod("SendClick", flags)!.Invoke(window, [window, new RoutedEventArgs()]);
            check(!send.IsEnabled && !models.IsEnabled && status.Text != "connected" && Control<Button>("ConnectButton").IsEnabled, "unavailable generation client requires reconnection before the next send");
            check(history.Count == 2 && !history[0].Complete && !Build("later").Contains("unsuccessful-task"), "generation failure does not promote the user request into later context");
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        CheckLongSession(check);
    }

    private static void CheckLongSession(Action<bool, string> check)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "session-" + Guid.NewGuid().ToString("N"));
        var book = new NovelProject { Entries = [new NovelEntry()] };
        using (var store = new ProjectStore(dir)) store.Save(book);
        var window = new MainWindow(null);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        var history = (List<ChatRecord>)typeof(MainWindow).GetField("_chat", flags)!.GetValue(window)!;
        var cards = ((StackPanel)window.FindName("ChatMessages")).Children;
        var header = cards[0];
        try
        {
            Call("OpenFolder", dir);
            for (int i = 0; i < 101; ++i)
            {
                var record = new ChatRecord { Role = i % 2 == 0 ? "user" : "assistant", Text = $"line-{i}" };
                history.Add(record);
                Call("AddChatCard", record);
            }
            var answer = new ChatRecord { Role = "assistant", EntryId = book.Entries[0].Id };
            var (text, actions) = ((TextBox, WrapPanel))Call("AddChatCard", answer)!;
            text.AppendText(new string('墨', 40000));
            text.AppendText("结尾🌊");
            answer.Text = text.Text;
            history.Add(answer);
            Call("AddAdoptionButtons", actions, answer, book.Id);
            Call("PersistChat");
            check(cards.Count == 41 && cards[0] == header && text.Text.EndsWith("结尾🌊") && !text.CanUndo,
                "a long chat keeps only recent cards and the complete streaming reply without an undo buffer");
            for (int i = 0; i < 50; ++i) Call("AddNotice", $"notice-{i}");
            check(cards.Count == 41 && cards[0] == header, "connection notices also respect the card budget");
            Call("ClearChatForProject");
            check(history.Count == 100 && history[0].Text == "line-2" && history[^1].Text == answer.Text && cards.Count == 41,
                "reloading preserves the latest 100 records independently of the 40 visible cards");

            var copy = dir + "-copy";
            using (var store = new ProjectStore(copy)) store.Save(new NovelProject { Id = book.Id, Entries = [new NovelEntry()] });
            Call("OpenFolder", copy);
            var append = actions.Children.OfType<Button>().Single(b => Equals(b.Content, "追加原条目"));
            append.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(cards.Count == 1 && cards[0] == header && history.Count == 0,
                "an old reply action cannot reach another manuscript with the same project id");
        }
        finally { window.Close(); }
    }
}
