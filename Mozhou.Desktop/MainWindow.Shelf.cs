using System.IO;
using System.Windows;
using Microsoft.Win32;
using Mozhou.Core;
using static Mozhou.Desktop.BookshelfStartup;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private readonly BookshelfStore _bookshelf = new(SettingsStore.DataRoot);
    private bool _onShelf = true;
    private string? _shelfNotice;
    private CancellationTokenSource? _shelfRefresh;

    private void WireBookshelf()
    {
        ShelfPane.OpenRequested += folder => TryOpenShelfBook(folder);
        ShelfPane.NewRequested += () => NewProjectClick(this, new RoutedEventArgs());
        ShelfPane.OpenExistingRequested += () => OpenProjectClick(this, new RoutedEventArgs());
        ShelfPane.ImportExchangeRequested += () => ImportBookClick(this, new RoutedEventArgs());
        ShelfPane.ForgetRequested += ForgetShelfBook;
        ShelfPane.LocateRequested += LocateShelfBook;
        ShelfPane.MaintenanceRequested += ShowMaintenance;
        ShelfPane.ProtectionButton.Click += ShowProtectionClick;
    }

    private void InitializeBookshelf()
    {
        try
        {
            if (!_bookshelf.Exists)
                _shelfNotice = BookshelfStartup.Seed(_bookshelf, SettingsStore.DataRoot, _settings.LastProjectPath);
        }
        catch (Exception ex) { _shelfNotice = "书架信息无法读取，原文件已保留。你仍可以打开 / 导入小说。\n" + ex.Message; }
        ShowBookshelf();
    }

    private bool CanSwitchProjects()
    {
        if (!_generating && !_connecting) return true;
        string message = _generating ? "请先停止当前生成，等待结束后再切换小说。" : "正在连接 Codex，请稍候再切换小说。";
        AiStatus.Text = message;
        if (_onShelf) ShelfPane.SetNotice(message);
        else SetSaveStatus(message, true);
        return false;
    }

    private bool TryShowBookshelf()
    {
        if (!CanSwitchProjects() || !Flush()) return false;
        RememberCurrentProject();
        _saveTimer.Stop();
        DetachBookViews();
        ClearReferenceImages();
        _store?.Dispose();
        _store = null; _selected = null; _project = new NovelProject(); _dirty = false;
        _replacementUndo = null; _ledger = null; _pendingWords.Clear();
        PromptBox.Clear(); ClearChatForProject();
        ShowBookshelf();
        return true;
    }

    private void DetachBookViews()
    {
        ClearReferencePane();
        EndDesk();
        // Collapsing the editor alone leaves its item sources, undo stacks and graph alive.
        _loading = _graphRefreshing = true;
        try
        {
            _pressedChapter = _draggingChapter = null;
            _dragToken = null;
            ChapterInsert.Visibility = Visibility.Collapsed;
            EntryList.ItemsSource = null;
            GraphFocus.ItemsSource = null;
            CharacterGraph.ClearProject();
            foreach (var box in new[] { TitleBox, GroupBox, TagsBox, SummaryBox, ContentBox, SearchBox, PromptBox })
            {
                var undo = box.IsUndoEnabled;
                box.IsUndoEnabled = false;
                box.Clear();
                box.IsUndoEnabled = undo;
            }
            ProjectTitle.Text = ProjectDescription.Text = EditorBreadcrumb.Text = PathStatus.Text = "";
            PathStatus.ToolTip = ForeshadowReminder.ToolTip = null;
        }
        finally { _loading = _graphRefreshing = false; }
    }

    private void ReturnToShelfClick(object sender, RoutedEventArgs e) => TryShowBookshelf();

    private void ShowBookshelf()
    {
        _onShelf = true;
        EditorShell.Visibility = Visibility.Collapsed;
        ShelfPane.Visibility = Visibility.Visible;
        Title = "墨舟 · 小说书架";
        RefreshBookshelf();
    }

    private void RefreshBookshelf()
    {
        StopShelfRefresh();
        _shelfRefresh = new CancellationTokenSource();
        var token = _shelfRefresh.Token;
        ShelfPane.SetNotice(_shelfNotice);
        _ = Task.Run(() =>
        {
            void Publish(Action display)
            {
                if (!token.IsCancellationRequested)
                    Dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested && _onShelf) display(); });
            }
            try
            {
                token.ThrowIfCancellationRequested();
                var cached = _bookshelf.Read();
                Publish(() => ShelfPane.SetBooks(cached));
                var updated = _bookshelf.Refresh(token);
                Publish(() => ShelfPane.SetBooks(updated));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Publish(() => ShelfPane.SetNotice("书架列表暂时无法刷新，小说文件仍保存在原目录。可通过“打开 / 导入小说”继续写作。\n" + ex.Message));
            }
        });
    }

    private void StopShelfRefresh()
    {
        _shelfRefresh?.Cancel();
        _shelfRefresh?.Dispose();
        _shelfRefresh = null;
    }

    private bool TryOpenShelfBook(string folder)
    {
        if (!CanSwitchProjects() || !Flush()) return false;
        try { OpenFolder(ProjectFolder(folder)); return true; }
        catch (Exception ex)
        {
            _shelfNotice = "这本小说暂时无法打开。若小说文件已移动，可在卡片菜单中选择“重新定位”。\n" + ex.Message;
            ShelfPane.SetNotice(_shelfNotice);
            if (!_onShelf) SetSaveStatus("打开小说失败：" + ex.Message, true);
            return false;
        }
    }

    private void ShowEditor()
    {
        StopShelfRefresh();
        if (_focus) FocusClick(this, new RoutedEventArgs());
        _onShelf = false;
        ShelfPane.Visibility = Visibility.Collapsed;
        EditorShell.Visibility = Visibility.Visible;
        Title = _project.Title + " · 墨舟";
    }

    private void RememberCurrentProject()
    {
        if (_store == null || _dirty) return;
        try { _bookshelf.Remember(_store.Location, _project); _shelfNotice = null; }
        catch (Exception ex) { _shelfNotice = "小说可以继续编辑，但书架记录尚未更新：" + ex.Message; }
    }

    private void ForgetShelfBook(string folder)
    {
        try
        {
            _bookshelf.Forget(folder);
            if (!string.IsNullOrWhiteSpace(_settings.LastProjectPath)
                && string.Equals(ProjectFolder(_settings.LastProjectPath), ProjectFolder(folder), StringComparison.OrdinalIgnoreCase))
            { _settings.LastProjectPath = null; SavePreferences(); }
            _shelfNotice = "已移出书架。小说文件仍保留在原文件夹，可随时重新打开。";
            RefreshBookshelf();
        }
        catch (Exception ex) { ShelfPane.SetNotice("未能更新书架：" + ex.Message); }
    }

    private void LocateShelfBook(string folder)
    {
        if (!CanSwitchProjects() || !Flush()) return;
        string selected;
        if (!Directory.Exists(folder) && folder.EndsWith(".mozhou", StringComparison.OrdinalIgnoreCase))
        {
            var dialog = new OpenFileDialog { Title = "选择这本小说现在的文档", Filter = "墨舟小说文档|*.mozhou", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            selected = dialog.FileName;
        }
        else
        {
            var dialog = new OpenFolderDialog { Title = "选择旧版小说现在所在的文件夹", InitialDirectory = Directory.Exists(folder) ? folder : SettingsStore.DataRoot };
            if (dialog.ShowDialog(this) != true) return;
            selected = dialog.FolderName;
        }
        if (!TryOpenShelfBook(selected)) return;
        if (string.Equals(ProjectFolder(folder), ProjectFolder(selected), StringComparison.OrdinalIgnoreCase)) return;
        try { _bookshelf.Forget(folder); }
        catch (Exception ex) { SetSaveStatus("小说已打开，但旧书架记录未移除：" + ex.Message, true); }
    }
}
