using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private void ImportBookClick(object sender, RoutedEventArgs e)
    {
        if (!CanSwitchProjects() || !Flush()) return;
        var source = new OpenFileDialog
        {
            Title = "导入 Word 或 EPUB", CheckFileExists = true,
            Filter = "Word 和 EPUB|*.docx;*.epub|Word 文档|*.docx|EPUB 电子书|*.epub"
        };
        if (source.ShowDialog(this) != true) return;
        try
        {
            string path = source.FileName;
            var book = RunExchange("正在读取章节…", () => BookExchange.Import(path));
            var preview = new ExchangePreviewWindow(book) { Owner = this };
            if (preview.ShowDialog() != true) return;
            book.Title = preview.BookTitle.Text.Trim();
            var destination = new SaveFileDialog
            {
                Title = "导入到新书稿", Filter = "墨舟书稿|*.mozhou", DefaultExt = ".mozhou",
                FileName = SafeFilename(book.Title) + ".mozhou", InitialDirectory = ProjectSaveDirectory(),
                OverwritePrompt = false
            };
            if (destination.ShowDialog(this) != true) return;
            string target = destination.FileName;
            ValidateNewDocumentPath(target);
            if (!CanSwitchProjects() || !Flush()) return;
            var current = _store;
            RunExchange("正在创建新书稿…", () => { BookExchange.CreateDocument(book, target, current); return true; });
            OpenFolder(target);
            SetSaveStatus($"导入完成 · {book.Entries.Count} 章", false);
        }
        catch (Exception ex) { ShowError("导入失败", ex); }
    }

    private void ExportWordClick(object sender, RoutedEventArgs e) => ExportBook(".docx", "Word 文档");
    private void ExportEpubClick(object sender, RoutedEventArgs e) => ExportBook(".epub", "EPUB 电子书");

    private void ExportBook(string extension, string format)
    {
        if (_store == null || !Flush()) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出正文为 " + format, Filter = $"{format}|*{extension}", DefaultExt = extension,
            FileName = SafeFilename(_project.Title) + extension, InitialDirectory = ProjectSaveDirectory(),
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string path = dialog.FileName;
            if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择扩展名为 " + extension + " 的文件。");
            bool replace = File.Exists(path);
            if (replace && MessageBox.Show(this, $"确定要替换已有的文件吗？\n{path}", "替换导出文件",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var store = _store;
            if (ReviewExport() is not bool typeset) return;
            RunExchange("正在导出正文…", () => { store.ExportReviewed(path,extension[1..],typeset,replace); return true; });
            SetSaveStatus("已导出 " + Path.GetFileName(path), false);
        }
        catch (Exception ex) { ShowError("导出失败", ex); }
    }

    // Keep the owner modal and the dispatcher responsive during packaging.
    private T RunExchange<T>(string message, Func<T> work)
    {
        var wait = new Window
        {
            Owner = this, Title = "墨舟", Width = 320, Height = 145, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Cursor = Cursors.Wait,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Children =
                {
                    new TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 18) },
                    new ProgressBar { IsIndeterminate = true, Height = 5 }
                }
            }
        };
        bool done = false;
        T result = default!;
        Exception? failure = null;
        wait.Closing += (_, args) => args.Cancel = !done;
        wait.Loaded += async (_, _) =>
        {
            try { result = await Task.Run(work); }
            catch (Exception ex) { failure = ex; }
            finally { done = true; wait.Close(); }
        };
        wait.ShowDialog();
        if (failure != null) throw new IOException(failure.Message, failure);
        return result;
    }
}

internal sealed class ExchangePreviewWindow : Window
{
    internal TextBox BookTitle { get; } = new();
    internal ListBox Chapters { get; } = new();
    internal TextBox Sample { get; } = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(16), FontSize = 16, VerticalContentAlignment = VerticalAlignment.Top
    };
    internal Button Confirm { get; } = new() { Content = "选择新书稿位置…", IsDefault = true };

    internal ExchangePreviewWindow(NovelProject book)
    {
        Style = (Style)FindResource(typeof(Window));
        Title = "导入预览 · 墨舟";
        Width = Math.Min(850, SystemParameters.WorkArea.Width);
        Height = Math.Min(610, SystemParameters.WorkArea.Height);
        MinWidth = 540; MinHeight = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(20) };
        Content = root;
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = $"书名　·　共 {book.Entries.Count:N0} 章", FontWeight = FontWeights.SemiBold, FontSize = 17 });
        BookTitle.Margin = new Thickness(0, 8, 0, 14);
        BookTitle.TextChanged += (_, _) => Confirm.IsEnabled = !string.IsNullOrWhiteSpace(BookTitle.Text);
        BookTitle.Text = book.Title;
        header.Children.Add(BookTitle);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new StackPanel();
        var note = new TextBlock
        {
            Margin = new Thickness(0, 12, 0, 12), TextWrapping = TextWrapping.Wrap,
            Text = "请核对分卷、章节和正文。仅导入文字，图片、批注、脚注和原版式不会保留。新建书稿时将保留原文件。"
        };
        note.SetResourceReference(ForegroundProperty, "Muted");
        footer.Children.Add(note);
        Confirm.Style = (Style)FindResource("Primary");
        Confirm.Click += (_, _) => DialogResult = true;
        footer.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 10, 0) }, Confirm }
        });
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.35, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.65, GridUnitType.Star) });
        Chapters.Margin = new Thickness(0, 0, 12, 0);
        Chapters.ItemsSource = book.Entries.Select((e, i) =>
            $"{i + 1:D2}　{(e.Group.Length == 0 ? "" : e.Group + " · ")}{e.Title}").ToList();
        Chapters.SelectionChanged += (_, _) =>
        {
            if (Chapters.SelectedIndex < 0) return;
            string text = book.Entries[Chapters.SelectedIndex].Content;
            Sample.Text = text.Length <= 12000 ? text :
                text[..(char.IsHighSurrogate(text[11999]) ? 11999 : 12000)] + "\r\n\r\n（预览已截短，导入将保留全文）";
            Sample.ScrollToHome();
        };
        Chapters.SelectedIndex = 0;
        grid.Children.Add(Chapters);
        Grid.SetColumn(Sample, 1);
        grid.Children.Add(Sample);
        root.Children.Add(grid);
    }
}
