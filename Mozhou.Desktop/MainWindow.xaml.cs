using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Mozhou.Core;
namespace Mozhou.Desktop;
public partial class MainWindow : Window
{
    private NovelProject _project = new();
    private ProjectStore? _store;
    private NovelEntry? _selected;
    private string _section = "chapter";
    private bool _loading, _refreshing, _dirty, _focus, _closeRequested;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly UserSettings _settings;
    private readonly ManuscriptStatistics _statistics = new();
    private static readonly Dictionary<string, string> SectionNames = new() { ["chapter"] = "正文写作", ["character"] = "人设档案", ["graph"] = "人物关系", ["outline"] = "故事大纲", ["world"] = "世界观设定", ["note"] = "灵感笔记", ["memory"] = "长期记忆" };
    public MainWindow(string? initialProject)
    {
        InitializeComponent(); _settings = SettingsStore.Read(); WireBookshelf(); WireReferenceImages(); ApplyAppearance();
        ChapterHost.Content = BuildChapterBar();
        InstallWritingAids();
        ContentBox.TextChanged += (_, _) =>
        {
            if (_referenceOpen && (ReferenceSource.SelectedItem as DeskReference)?.Id == _selected?.Id) UpdateReferenceText();
        };
        _saveTimer.Tick += (_, _) => BeginAutoSave();
        _draftClock.Tick += PreserveDraft;
        Activated += (_, _) => { if (_store != null) UpdateGoalDisplay(); };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.S) { Flush(); e.Handled = true; }
            else if (_store != null && e.Key is Key.F or Key.H) { e.Handled = true; FindBookClick(this, e); }
        };
        CharacterGraph.Changed += () => { MarkDirty(); Flush(); };
        CharacterGraph.CharacterOpened += entry => { if (!Flush()) return; _section = "character"; RefreshNavigation(); RefreshList(entry.Id); };
        CharacterGraph.RelationSelected += EditRelation;
        Loaded += (_, _) => InitializeProject(initialProject);
    }
    private void InitializeProject(string? initial)
    {
        InitializeBookshelf();
        if (!string.IsNullOrWhiteSpace(initial)) TryOpenShelfBook(initial);
    }
    private void OpenFolder(string folder)
    {
        FinishAutoSave();
        var store = new ProjectStore(folder);
        NovelProject project;
        try { project = store.Load(); }
        catch (Exception ex) when ((ex is System.Text.Json.JsonException || ex is InvalidDataException || ex is FileNotFoundException) && HasPreviousVersion(store))
        {
            if (MessageBox.Show(this, "小说内容无法读取，但发现了上一次保存的备份。\n是否恢复该备份？恢复前的内容会保留在保存历史中。\n\n原因：" + ex.Message, "恢复小说备份", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) throw;
            project = store.RestorePrevious();
        }
        // Keep the editor intact until loading the replacement has succeeded.
        if (_store != null) DetachBookViews();
        CloseReferencePreview();
        _store?.Dispose();
        _store = store; _project = project; _selected = null; _dirty = false; _section = "chapter";
        _chapters = new ChapterDesk(SettingsStore.DataRoot, store.Location, project);
        _replacementUndo = null;
        OpenWritingLedger(store.Location, project.Id);
        _settings.LastProjectPath = store.Location; SavePreferences();
        ProjectTitle.Text = project.Title; ProjectDescription.Text = string.IsNullOrWhiteSpace(project.Description) ? "属于你的故事，在这里展开。" : project.Description;
        PathStatus.Text = store.Location; PathStatus.ToolTip = store.Location;
        _loading = true; SearchBox.Text = ""; _loading = false;
        RefreshNavigation(); RefreshList(); UpdateCounts(); SetSaveStatus("● 已保存到本地", false);
        PromptBox.Clear(); ClearChatForProject();
        RememberCurrentProject(); ShowEditor();
        OfferRecovery(store);
    }
    private static bool HasPreviousVersion(ProjectStore store)
    {
        try { return store.IsDocument ? new SingleFileDocument(store.Location).ReadFile("project.mozhou.json.bak") != null : File.Exists(store.FilePath + ".bak"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }
    private void SavePreferences()
    {
        try { SettingsStore.Write(_settings); }
        catch { /* Preferences never prevent a manuscript operation. */ }
    }
    private void NavClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string kind } || !Flush()) return;
        _section = kind; _loading = true; SearchBox.Text = ""; _loading = false;
        RefreshNavigation(); RefreshList();
    }
    private void RefreshNavigation()
    {
        foreach (var button in NavStack.Children.OfType<Button>())
        {
            bool selected = (string?)button.Tag == _section;
            button.Background = selected ? (Brush)FindResource("Selection") : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(selected ? "Accent" : "Muted");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        SectionTitle.Text = _section == "graph" ? "关系中的人物" : SectionNames[_section];
        EditorPane.Visibility = _section == "graph" ? Visibility.Collapsed : Visibility.Visible;
        GraphPane.Visibility = _section == "graph" ? Visibility.Visible : Visibility.Collapsed;
        EmptyPane.Visibility = Visibility.Collapsed;
        if (_section == "graph") RefreshGraph();
    }
    private static bool Matches(NovelEntry entry, string query) => query.Length == 0
        || entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Summary.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Tags.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Content.Contains(query, StringComparison.OrdinalIgnoreCase);

    private List<NovelEntry> MatchingEntries(string query)
    {
        var kind = _section == "graph" ? "character" : _section;
        return _project.Entries.Where(x => x.Kind == kind && Matches(x, query)).ToList();
    }

    private void DisplayEntries(List<NovelEntry> items, NovelEntry? entry, bool outsideFilter = false)
    {
        _refreshing = true;
        try
        {
            EntryList.ItemsSource = items;
            EntryList.SelectedItem = entry;
            EntryCount.Text = outsideFilter ? $"{items.Count} 项 · 未匹配" : $"{items.Count} 个条目";
            MoveControls.IsEnabled = string.IsNullOrWhiteSpace(SearchBox.Text);
            EntryList.AllowDrop = _section=="chapter" && MoveControls.IsEnabled;
            EntryList.ToolTip = _section!="chapter" ? null : EntryList.AllowDrop
                ? "拖动章节，放到目标章节的上方或下方" : "清空搜索后可拖动章节排序";
            MoveControls.ToolTip = MoveControls.IsEnabled ? null : "清空搜索后可调整条目顺序";
        }
        finally { _refreshing = false; }
    }
    private void RefreshList(string? selectedId = null)
    {
        if (EntryList == null) return;
        // An explicit destination (graph card, new note) takes precedence over the old page's filter.
        if (selectedId != null && SearchBox.Text.Length != 0)
        {
            _loading = true;
            try { SearchBox.Clear(); }
            finally { _loading = false; }
        }
        var items = MatchingEntries(SearchBox.Text.Trim());
        var entry = items.FirstOrDefault(x => x.Id == (selectedId ?? _selected?.Id));
        if (selectedId == null)
        {
            var last = _chapters?.Last(_section == "graph" ? "character" : _section);
            entry ??= items.FirstOrDefault(x => x.Id == last) ?? items.FirstOrDefault();
        }
        DisplayEntries(items, entry);
        SelectEntry(entry);
        if (entry != null) EntryList.ScrollIntoView(entry);
    }
    private void RefreshAfterSave()
    {
        var query = SearchBox.Text.Trim();
        if (query.Length == 0) EntryList.Items.Refresh();
        else
        {
            // Editing can remove the only match. Do not move the caret to a different manuscript.
            var items = MatchingEntries(query);
            var chosen = EntryList.SelectedItem as NovelEntry ?? _selected;
            var outside = chosen != null && !items.Contains(chosen);
            DisplayEntries(items, outside ? null : chosen, outside);
        }
        UpdateCounts();
        UpdateForeshadowReminder();
        RefreshChapterBar();
    }
    private void EntrySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _loading) return;
        if (!Flush()) { _refreshing = true; EntryList.SelectedItem = _selected; _refreshing = false; return; }
        SelectEntry(EntryList.SelectedItem as NovelEntry);
    }
    private void SelectEntry(NovelEntry? entry)
    {
        CaptureDesk();
        _selected = entry; _loading = true;
        TitleBox.Text = entry?.Title ?? ""; GroupBox.Text = entry?.Group ?? ""; SummaryBox.Text = entry?.Summary ?? ""; TagsBox.Text = entry?.Tags ?? ""; ContentBox.Text = entry?.Content ?? "";
        foreach (var box in new[] { TitleBox, GroupBox, TagsBox, SummaryBox, ContentBox }) { box.IsUndoEnabled = false; box.IsUndoEnabled = true; }
        GroupLabel.Text = entry?.Kind == "character" ? "所属阵营 / 身份" : entry?.Kind == "chapter" ? "所属分卷" : "分类";
        EditorBreadcrumb.Text = $"{_project.Title}  /  {SectionNames.GetValueOrDefault(entry?.Kind ?? _section, "创作资料")}";
        _loading = false;
        RestoreDeskView();
        RefreshChapterBar();
        RefreshReferenceImages();
        if (_section != "graph") { EditorPane.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible; EmptyPane.Visibility = entry == null ? Visibility.Visible : Visibility.Collapsed; }
        UpdateCounts();
        UpdateForeshadowReminder();
        RefreshReferencePane();
    }
    private void EditorChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _selected == null) return;
        var recordWords = sender == ContentBox && _selected.Kind == "chapter";
        var before = recordWords ? _statistics.GetEntryStatistics(_selected).WordCount : 0;
        _selected.Title = TitleBox.Text; _selected.Group = GroupBox.Text; _selected.Tags = TagsBox.Text; _selected.Summary = SummaryBox.Text; _selected.Content = ContentBox.Text; _selected.UpdatedAt = DateTimeOffset.Now;
        if (recordWords) TrackWriting(_statistics.GetEntryStatistics(_selected).WordCount - before);
        MarkDirty(); UpdateCounts();
    }
    private void MarkDirty()
    {
        _revision++;
        _dirty = true;
        SetSaveStatus("● 有修改，正在等待保存…", false);
        _saveTimer.Stop();
        _saveTimer.Start();
        if (!_draftClock.IsEnabled) _draftClock.Start();
    }
    private bool Flush()
    {
        _saveTimer.Stop();
        if (!FinishAutoSave()) return false;
        if (_store == null) return true;
        // A previous manuscript save succeeded while the local ledger was busy.
        if (!_dirty && (_pendingWords.Count > 0 || _statsWarning != null)) SaveWritingProgress(new(_pendingWords));
        if (_dirty) try
        {
            _project.UpdatedAt = DateTimeOffset.Now; _store.Save(_project); _dirty = false;
            SaveWritingProgress(new(_pendingWords));
            ProtectedSave($"● 已保存到本地 · {DateTime.Now:HH:mm:ss}");
            RefreshAfterSave();
        }
        catch (Exception ex) { return SaveFailed(ex); }
        if (_chatSaveFailed) PersistChat();
        if (_chatSaveFailed) { SetSaveStatus("对话尚未保存，请在「项目」中另存为墨舟文档，保留当前聊天。", true); return false; }
        return true;
    }
    private void SetSaveStatus(string text, bool error) { SaveStatus.Text = text; if (!error) SaveStatus.ToolTip = null; SaveStatus.Foreground = (Brush)FindResource(error ? "ErrorInk" : "SavedInk"); }
    private void UpdateCounts()
    {
        var entry = _statistics.GetEntryStatistics(_selected);
        EntryWords.Text = $"{entry.WordCount:N0} 字 · {entry.ParagraphCount} 段";
        TotalWords.Text = $"{_statistics.GetChapterWordCount(_project):N0}";
        UpdateGoalDisplay();
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) { if (!_loading && _store != null && Flush()) RefreshList(); }
    private void AddEntryClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !Flush()) return;
        string kind = _section == "graph" ? "character" : _section;
        var entry = ProjectContent.CreateEntry(kind);
        var title = Dialogs.Input(this, "新建" + SectionNames[kind], "给这个条目取个名字", entry.Title);
        if (title == null) return;
        entry.Title = title;
        if (kind == "character") { int index = _project.Entries.Count(x => x.Kind == "character"); entry.X = 70 + (index % 3) * 235; entry.Y = 70 + (index / 3) * 180; }
        _project.Entries.Add(entry); _loading = true; SearchBox.Text = ""; _loading = false;
        MarkDirty(); Flush(); RefreshList(entry.Id); RefreshGraph(); ContentBox.Focus();
    }
    private void DeleteEntryClick(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _generating || !Flush()) return;
        if (_selected.Kind == "chapter")
        {
            if (MessageBox.Show(this,$"把「{_selected.Title}」移到回收站？正文、参考图与章节状态仍会保存在书稿中，可单独恢复。",
                "移到回收站",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var draft = _project.CreateSaveSnapshot();
            ChapterDesk.Recycle(draft,_selected.Id);
            CommitToolProject(draft,"章节已移入回收站");
            return;
        }
        if (MessageBox.Show(this, $"删除「{_selected.Title}」？\n人物的关联连线也会移除。可通过项目菜单恢复上一次保存。", "删除条目", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var id = _selected.Id; _project.Entries.Remove(_selected); _project.Relations.RemoveAll(r => r.FromId == id || r.ToId == id); foreach (var x in _project.Entries) x.LinkedIds.Remove(id);
        _selected = null; MarkDirty(); Flush(); RefreshList(); RefreshGraph();
    }
    private void MoveUpClick(object sender, RoutedEventArgs e) => MoveEntry(-1);
    private void MoveDownClick(object sender, RoutedEventArgs e) => MoveEntry(1);
    private void MoveEntry(int direction)
    {
        if (_selected == null || !string.IsNullOrWhiteSpace(SearchBox.Text) || !Flush()) return;
        var same = _project.Entries.Where(x => x.Kind == _selected.Kind).ToList(); int index = same.IndexOf(_selected), next = index + direction;
        if (next < 0 || next >= same.Count) return;
        int a = _project.Entries.IndexOf(_selected), b = _project.Entries.IndexOf(same[next]);
        (_project.Entries[a], _project.Entries[b]) = (_project.Entries[b], _project.Entries[a]); MarkDirty(); Flush(); RefreshList(_selected.Id);
    }
    private void FocusClick(object sender, RoutedEventArgs e)
    {
        _focus = !_focus; NavColumn.Width = new GridLength(_focus ? 0 : 154); ListColumn.Width = new GridLength(_focus ? 0 : 216); AssistantColumn.Width = new GridLength(_focus ? 0 : 316);
        NavigationPane.Visibility = ListPane.Visibility = AssistantPane.Visibility = _focus ? Visibility.Collapsed : Visibility.Visible; FocusButton.Content = _focus ? "退出专注" : "专注写作";
        UpdateSidePanel();
    }
    private void ShowError(string title, Exception ex) { SetSaveStatus(title + "：" + ex.Message, true); MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_generating)
        {
            e.Cancel = true; _closeRequested = true; _generationCancellation?.Cancel();
            SetSaveStatus("正在停止生成并保存已收到的回答，完成后关闭…", false); return;
        }
        if (!Flush() && MessageBox.Show(this, "保存尚未成功。关闭将丢失窗口内未保存的修改。仍然关闭？", "尚未保存", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        RememberCurrentProject();
        EndDesk();
        StopShelfRefresh();
        _api = null;
        ClearReferenceImages(); _store?.Dispose(); _store = null;
        _draftClock.Stop();
        _saveTimer.Stop(); _generationCancellation?.Cancel(); if (_codex != null) _ = _codex.DisposeAsync();
    }
}
