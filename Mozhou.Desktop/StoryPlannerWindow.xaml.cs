using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class StoryPlannerWindow : Window
{
    private NovelProject _book;
    private readonly bool _clue;
    private readonly string? _chapterId;
    private readonly Func<NovelProject, bool> _commit;
    private readonly StoryFilter[] _filters;
    private readonly StoryOrder[] _orders;
    private StoryPlanner _board;
    private bool _loading = true, _dirty, _adding;
    private StoryItem? Current => Records.SelectedItem as StoryItem;
    internal string? JumpId { get; private set; }

    internal StoryPlannerWindow(NovelProject book, bool clue, string? chapterId, string? selectedId, Func<NovelProject, bool> commit)
    {
        _book = book; _clue = clue; _chapterId = chapterId; _commit = commit;
        _board = new StoryPlanner(book, chapterId);
        InitializeComponent();
        Heading.Text = Title = clue ? "伏笔与回收" : "剧情时间线";
        NewItem.Content = clue ? "＋ 新建伏笔" : "＋ 新建事件";
        TitleCaption.Text = clue ? "伏笔名称" : "事件名称";
        GroupCaption.Text = clue ? "分类" : "故事时间 · 可自定";
        GroupBox.ToolTip = clue ? "例如 人物身世、遗失物品" : "例如 2026-3-14、永宁三年春、相识后第五天";
        SourceCaption.Text = clue ? "埋设章节" : "关联章节";
        DetailsCaption.Text = clue ? "埋设细节与回收方式" : "事件经过、地点与人物";
        Details.Height = clue ? 124 : 208;
        SaveItem.Content = clue ? "保存伏笔" : "保存事件";
        Payoff.Visibility = clue ? Visibility.Visible : Visibility.Collapsed;
        _filters = clue ? [StoryFilter.All, StoryFilter.Here, StoryFilter.Pending, StoryFilter.Due, StoryFilter.Resolved, StoryFilter.Broken]
                        : [StoryFilter.All, StoryFilter.Here, StoryFilter.Broken];
        Filter.ItemsSource = _filters.Select(f => f switch
        {
            StoryFilter.Here => "关联本章", StoryFilter.Pending => "未回收", StoryFilter.Due => "本章到期及逾期",
            StoryFilter.Resolved => "已回收", StoryFilter.Broken => "检查章节", _ => "全部"
        }).ToArray();
        _orders = [StoryOrder.Manual, StoryOrder.Source, clue ? StoryOrder.Target : StoryOrder.Time];
        Order.ItemsSource = new[] { "自定顺序", clue ? "按埋设章节" : "按章节", clue ? "按预计回收" : "按故事日期" };
        Order.ToolTip = clue ? "未关联的章节排在末尾" : "年月日按日期排序，其他故事时间按自定顺序列在末尾";
        Order.SelectedIndex = Filter.SelectedIndex = 0;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (_dirty) SaveClick(this, e);
            }
        };
        RefreshRows(selectedId);
    }

    private void ViewChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading && !_dirty && Filter.SelectedIndex >= 0 && Order.SelectedIndex >= 0) RefreshRows(Current?.Id);
    }

    private void RefreshRows(string? select, bool reveal = false)
    {
        _loading = true;
        var all = _board.Rows(_clue);
        var rows = _board.Rows(_clue, _orders[Order.SelectedIndex], _filters[Filter.SelectedIndex], Search.Text);
        if (reveal && !rows.Any(r => r.Id == select))
        {
            Filter.SelectedIndex = 0; Search.Clear();
            rows = _board.Rows(_clue, _orders[Order.SelectedIndex]);
        }
        Records.ItemsSource = rows;
        Records.SelectedItem = rows.FirstOrDefault(r => r.Id == select) ?? rows.FirstOrDefault();
        if (Current != null) Records.ScrollIntoView(Current);
        Count.Text = $"{rows.Count} / {all.Count} 项";
        EmptyList.Text = rows.Count > 0 ? "" : all.Count == 0 ? "点击右上角的「＋」开始记录" : "没有匹配的记录";
        var here = _board.Here == null ? "未选章节" : "当前  " + _board.Here;
        var n = all.Count(r => !r.Fields.Resolved);
        var due = all.Count(r => r.State is StoryState.Due or StoryState.Overdue);
        Overview.Text = _clue ? $"{n} 条未回收  ·  {(_board.Here == null ? "选中正文查看到期提醒" : $"{due} 条到期或逾期")}  ·  {here}"
                              : $"{all.Count} 件事件  ·  {here}";
        Present(Current);
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && !_dirty) Present(Current);
    }

    private void Present(StoryItem? item, bool adding = false)
    {
        _loading = true;
        _adding = adding;
        Fields.IsEnabled = adding || item != null;
        var fields = item?.Fields ?? new StoryFields("", Source: adding ? _board.Here?.Id : null);
        TitleBox.Text = fields.Title; GroupBox.Text = fields.Group; TagsBox.Text = fields.Tags; Details.Text = fields.Content;
        foreach (var box in new[] { TitleBox, GroupBox, TagsBox, Details }) { box.IsUndoEnabled = false; box.IsUndoEnabled = true; }
        Fill(SourceChapter, fields.Source); Fill(DueChapter, fields.Due); Fill(PaidChapter, fields.Paid);
        Resolved.IsChecked = fields.Resolved; PaidPanel.Visibility = fields.Resolved ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;
        SetDirty(adding);
    }

    private void Fill(ComboBox combo, string? id)
    {
        var choices = new List<StoryChapter> { new("", 0, "未关联") };
        choices.AddRange(_board.Chapters);
        var selected = id == null ? choices[0] : choices.Find(c => c.Id == id);
        if (selected == null) choices.Add(selected = new StoryChapter(id!, 0, "章节已删除，请重新选择"));
        combo.ItemsSource = choices; combo.SelectedItem = selected;
    }

    private static string? KeyOf(ComboBox combo) => combo.SelectedItem is StoryChapter { Id.Length: > 0 } chapter ? chapter.Id : null;
    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        Browser.IsEnabled = NewItem.IsEnabled = !dirty;
        Remove.IsEnabled = !dirty && Current != null;
        SaveItem.IsEnabled = dirty;
        Discard.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        Done.Visibility = dirty ? Visibility.Collapsed : Visibility.Visible;
        GoSource.IsEnabled = !dirty && Current?.Source != null;
        GoDue.IsEnabled = !dirty && Current?.Due != null;
        GoPaid.IsEnabled = !dirty && Current?.Paid != null;
        bool move = Order.SelectedIndex == 0 && Filter.SelectedIndex == 0 && Search.Text.Trim().Length == 0 && Current != null;
        Up.IsEnabled = move && Records.SelectedIndex > 0;
        Down.IsEnabled = move && Records.SelectedIndex < Records.Items.Count - 1;
        Notice.Text = dirty ? "请先保存或放弃修改，再切换记录。"
            : Current?.State == StoryState.Broken ? "关联章节已删除或顺序有变，请检查并重新选择。"
            : Current?.State == StoryState.Overdue ? "已超过预计回收章节。回收后请勾选「已回收」并保存。"
            : Current?.State == StoryState.Due ? "这条伏笔预计在本章回收。"
            : _clue ? "到期提醒按当前打开的正文章节和全书章节顺序计算。" : "虚构日期可直接填写，并用上移、下移调整顺序。";
    }

    private void Edited(object sender, RoutedEventArgs e) { if (!_loading) SetDirty(true); }

    private void ResolvedChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool resolved = Resolved.IsChecked == true;
        PaidPanel.Visibility = resolved ? Visibility.Visible : Visibility.Collapsed;
        if (resolved && PaidChapter.SelectedIndex == 0 && _board.Here != null) PaidChapter.SelectedItem = _board.Here;
        SetDirty(true);
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        _loading = true; Records.SelectedIndex = -1;
        Present(null, true); TitleBox.Focus();
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (!_dirty || (!_adding && Current == null)) return;
        var fields = new StoryFields(TitleBox.Text, GroupBox.Text, TagsBox.Text, Details.Text, KeyOf(SourceChapter),
            KeyOf(DueChapter), Resolved.IsChecked == true, KeyOf(PaidChapter));
        var draft = _book.CreateSaveSnapshot();
        try
        {
            var id = StoryPlanner.Save(draft, _clue, _adding ? null : Current!.Id, fields);
            Commit(draft, id);
        }
        catch (ArgumentException ex) { Notice.Text = ex.Message; }
    }

    private void MoveClick(object sender, RoutedEventArgs e)
    {
        if (_dirty || Current == null || sender is not Button { IsEnabled: true }) return;
        var draft = _book.CreateSaveSnapshot();
        if (StoryPlanner.Move(draft, Current.Id, sender == Up ? -1 : 1)) Commit(draft, Current.Id);
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (_dirty || Current == null) return;
        if (MessageBox.Show(this, $"删除「{Current.Fields.Title}」？关联章节正文会保留。", "删除记录",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var draft = _book.CreateSaveSnapshot();
        StoryPlanner.Delete(draft, Current.Id); Commit(draft, null);
    }

    private void Commit(NovelProject draft, string? id)
    {
        if (!_commit(draft)) { Notice.Text = "保存失败，原稿未修改。请先保留填写内容，检查主窗口的保存提示。"; return; }
        _book = draft;
        _board = new StoryPlanner(draft, _chapterId);
        RefreshRows(id, id != null);
    }

    private void JumpClick(object sender, RoutedEventArgs e)
    {
        if (_dirty || Current == null) return;
        JumpId = (sender == GoSource ? Current.Source : sender == GoDue ? Current.Due : Current.Paid)?.Id;
        if (JumpId != null) Close();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => RefreshRows(Current?.Id);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void BeforeClose(object? sender, CancelEventArgs e)
    {
        if (_dirty && MessageBox.Show(this, "尚有修改未保存。放弃这些修改并关闭？", Title, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true;
    }
}
