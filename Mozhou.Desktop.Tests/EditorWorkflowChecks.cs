using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class EditorWorkflowChecks
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(root, "editing.mozhou");
        using var disk = new ProjectStore(path);
        disk.Save(new NovelProject { Title = "测试", Entries = [
            new NovelEntry { Title = "Start", Content = "original" },
            new NovelEntry { Title = "Else", Summary = "蓝天", Content = "second" },
            new NovelEntry { Kind = "character", Title = "Alpha" },
            new NovelEntry { Kind = "character", Title = "Beta" }
        ] });
        var w = new MainWindow(null);
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, Flags)!.Invoke(w, args);
        T Field<T>(string name) => (T)typeof(MainWindow).GetField(name, Flags)!.GetValue(w)!;
        T Control<T>(string name) => (T)w.FindName(name);
        void Navigate(string section) => Control<Panel>("NavStack").Children.OfType<Button>()
            .Single(x => Equals(x.Tag, section)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var timer = Field<DispatcherTimer>("_saveTimer");
        var query = Control<TextBox>("SearchBox");
        var list = Control<ListBox>("EntryList");
        var text = Control<TextBox>("ContentBox");
        var failures = new List<string>();
        void Verify(bool ok, string description)
        {
            if (ok) check(true, description);
            else failures.Add(description);
        }
        try
        {
            Call("OpenFolder", path);
            var book = Field<NovelProject>("_project");
            var graph = Control<GraphView>("CharacterGraph");
            var opened = (Action<NovelEntry>)typeof(GraphView).GetField("CharacterOpened", Flags)!.GetValue(graph)!;
            foreach (var filter in new[] { "Alpha", "no matches" })
            {
                Navigate("graph");
                query.Text = filter;
                opened(book.Entries[3]);
                Verify(list.SelectedItem == book.Entries[3] && Control<TextBox>("TitleBox").Text == "Beta",
                    "graph opens the requested character despite filter " + filter);
            }
            Navigate("chapter");
            query.Text = "start";
            Control<TextBox>("TitleBox").Text = "Revised";
            Verify((bool)Call("Flush")! && list.Items.Count == 0, "save removes stale matches from filtered list");
            Verify(Field<NovelEntry>("_selected") == book.Entries[0] && text.Text == "original", "refilter keeps the current editor attached to its draft");
            Call("MoveEntry", 1);
            Verify(query.Text == "start" && book.Entries[0].Title == "Revised", "filtered move cannot silently reorder a hidden chapter");
            text.Text = "start here";
            Verify((bool)Call("Flush")! && list.Items.Count == 1 && list.SelectedItem == book.Entries[0], "matching again reselects the edited entry");
            query.Text = "蓝天";
            Verify(list.SelectedItem == book.Entries[1], "search still matches summaries");
            Call("MoveEntry", -1);
            Verify(book.Entries[0].Title == "Revised", "filtered move cannot reorder a visible result past a hidden one");
            query.Text = "";
            Call("MoveEntry", -1);
            Verify(book.Entries[0].Title == "Else", "clearing search restores normal move operations");
            Call("MoveEntry", 1);
            list.SelectedIndex = 0;

            // A real pending SQLite write must leave the dispatcher free for the next keystroke.
            var frame = new DispatcherFrame();
            timer.Interval = TimeSpan.FromMilliseconds(10);
            EventHandler tick = (_, _) => frame.Continue = false;
            timer.Tick += tick;
            using (var held = new WriterLock(path))
            {
                text.Text = "first snapshot";
                Dispatcher.PushFrame(frame);
                timer.Tick -= tick;
                Verify(!Control<TextBlock>("SaveStatus").Text.Contains("失败") && Field<bool>("_dirty"),
                    "autosave returns to dispatcher before a held writer releases the document");
                text.Text = "second edit";
                timer.Stop();
            }
            Verify((bool)Call("Flush")! && disk.Load().Entries[0].Content == "second edit", "manual flush waits for autosave and commits the newer edit");
            var previous = new SingleFileDocument(path).ReadFile("project.mozhou.json.bak")!;
            Verify(System.Text.Json.JsonSerializer.Deserialize<NovelProject>(previous)!.Entries[0].Content == "first snapshot",
                "pending autosave writes its own snapshot, never the newer draft");

            disk.ReadChat();
            disk.SaveChat("[{\"Role\":\"user\",\"Text\":\"Other window\"}]"u8.ToArray());
            Call("PersistChat");
            Verify(Field<bool>("_chatSaveFailed"), "a second window cannot silently replace a newer chat");
            text.Text = "autosaved";
            var wait = new DispatcherFrame();
            var stop = DateTime.UtcNow.AddSeconds(10);
            var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            poll.Tick += (_, _) => { if (!Field<bool>("_dirty") || DateTime.UtcNow >= stop) wait.Continue = false; };
            poll.Start(); Dispatcher.PushFrame(wait); poll.Stop();
            Verify(!Field<bool>("_dirty") && disk.Load().Entries[0].Content == "autosaved", "timer alone persists and acknowledges the latest edit");
            Verify(Field<bool>("_chatSaveFailed") && !Control<TextBlock>("SaveStatus").Text.Contains("已保存到本地"),
                "successful manuscript autosave cannot hide an unresolved chat conflict");
            Call("ClearChatForProject");
            text.Text = "unsaved after autosave";
            var export = Path.Combine(root, "export.txt");
            Field<ProjectStore>("_store").ExportText(export);
            Verify(File.ReadAllText(export).Contains("unsaved after autosave"), "export still observes live draft after snapshot commit");
            Verify((bool)Call("TryShowBookshelf")! && disk.Load().Entries[0].Content == "unsaved after autosave", "leaving the editor drains the latest edit");
        }
        finally
        {
            timer.Stop();
            typeof(MainWindow).GetField("_chatSaveFailed", Flags)!.SetValue(w, false);
            typeof(MainWindow).GetField("_dirty", Flags)!.SetValue(w, false);
            w.Close();
        }
        if (failures.Count != 0) throw new Exception(string.Join(Environment.NewLine, failures));
    }

    private sealed class WriterLock : IDisposable
    {
        private readonly IntPtr _db;
        public WriterLock(string path)
        {
            if (sqlite3_open_v2(path, out _db, 2, IntPtr.Zero) != 0 ||
                sqlite3_exec(_db, "BEGIN IMMEDIATE", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
            {
                Dispose();
                throw new IOException("Could not hold test writer");
            }
        }
        public void Dispose() { if (_db != IntPtr.Zero) sqlite3_close_v2(_db); }
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr cb, IntPtr ctx, IntPtr error);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close_v2(IntPtr db);
    }
}
