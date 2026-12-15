using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class WorkspaceChecks
{
    public static void Run(Action<bool,string> check)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "workspace.mozhou");
        var book = ProjectContent.CreateDemo();
        book.Entries.Add(new NovelEntry { Title = "风", Content = "夜色已深。" });
        using (var store = new ProjectStore(path)) store.Save(book);
        var window = new MainWindow(null);
        object? Invoke(string method, params object[] args) => typeof(MainWindow)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window,args);
        Invoke("OpenFolder",path);
        var list = (ListBox)window.FindName("EntryList");
        var text = (TextBox)window.FindName("ContentBox");
        list.SelectedIndex = 1;
        text.CaretIndex = 3;
        foreach (var section in new[]{"character","chapter"})
            Invoke("NavClick",new Button { Tag=section },new RoutedEventArgs());
        check(list.SelectedIndex == 1 && text.CaretIndex == 3,"document remembers chapter after profile switch");
        Invoke("TryShowBookshelf");
        Invoke("OpenFolder",path);
        check(list.SelectedIndex == 1 && text.CaretIndex == 3,"document remembers chapter and caret after reopening");
        window.Close();
    }
}
