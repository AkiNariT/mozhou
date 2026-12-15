using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class PlannerTool : ToolWindow
{
    private NovelProject project;
    private readonly bool clue;
    private readonly string? chapterId;
    private readonly Func<NovelProject, Task> commit;
    private readonly StoryFilter[] filters;
    private readonly StoryOrder[] orders;
    private StoryPlanner board;
    private readonly ComboBox filter, order;
    private readonly TextBox query = Input("查找标题、经过、标签或章节");
    private readonly TextBox heading = Input(), group = Input(), tags = Input("标签");
    private readonly TextBox notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox source = Options([]), due = Options([]), paid = Options([]);
    private readonly CheckBox resolved = new() { Content = "已回收" };
    private readonly TextBlock overview = Label(), count = Label();
    private readonly ListBox records = List<StoryItem>(record =>
        Rows("Auto,Auto", Label(record.Fields.Title, 16), Label($"{record.Label}　·　{record.Reference}", 13)));
    private readonly Control browser, fields, paidPanel;
    private readonly Button create, remove, save, discard, up, down, goSource, goDue, goPaid;
    private bool binding, adding, dirty, confirmingClose;
    private StoryItem? Current => records.SelectedItem as StoryItem;
    internal string? JumpId { get; private set; }

    public PlannerTool(NovelProject book, bool clue, string? chapterId, string? preferred, Func<NovelProject, Task> commit)
        : base(clue ? "伏笔与回收" : "剧情时间线", 990, 704)
    {
        this.clue = clue;
        this.project = book;
        this.chapterId = chapterId;
        this.commit = commit;
        board = new StoryPlanner(book, chapterId);
        filters = clue ? [StoryFilter.All, StoryFilter.Here, StoryFilter.Pending, StoryFilter.Due, StoryFilter.Resolved, StoryFilter.Broken]
            : [StoryFilter.All, StoryFilter.Here, StoryFilter.Broken];
        orders = [StoryOrder.Manual, StoryOrder.Source, clue ? StoryOrder.Target : StoryOrder.Time];
        filter = Options(clue ? ["全部", "关联本章", "未回收", "到期及逾期", "已回收", "检查章节"] : ["全部", "关联本章", "检查章节"]);
        order = Options(["自定顺序", clue ? "按埋设章节" : "按章节", clue ? "按预计回收" : "按故事日期"]);
        up = Submit("上移", () => Move(-1));
        down = Submit("下移", () => Move(1));
        remove = Submit("删除", Delete);
        create = Act(clue ? "＋ 新建伏笔" : "＋ 新建事件", Add);
        goSource = Act("定位", () => Jump(Current?.Source));
        goDue = Act("定位", () => Jump(Current?.Due));
        goPaid = Act("定位", () => Jump(Current?.Paid));
        discard = Act("放弃修改", () => Refresh(Current?.Id));
        save = Submit(clue ? "保存伏笔" : "保存事件", Save, true);
        browser = Rows("Auto,Auto,*,Auto", query, Columns("*,*", filter, order), records,
            Columns("*,Auto,Auto", count, up, down));
        group.Watermark = clue ? "分类（如遗失物品）" : "故事时间（如 2026-3-14 或永宁三年春）";
        notes.Watermark = clue ? "埋设细节与回收方式" : "事件经过、地点与人物";
        paidPanel = Columns("Auto,*,Auto", Label("实际回收"), paid, goPaid);
        var payoff = Rows("Auto,Auto,Auto", Columns("Auto,*,Auto", Label("预计回收"), due, goDue), resolved, paidPanel);
        payoff.IsVisible = clue;
        fields = Rows("Auto,Auto,Auto,Auto,*", Columns("Auto,*", Label(clue ? "伏笔名称" : "事件名称"), heading),
            Columns("3*,2*", group, tags), Columns("Auto,*,Auto", Label(clue ? "埋设章节" : "关联章节"), source, goSource),
            payoff, notes);
        LayoutBody(Rows("Auto,*", Columns("*,Auto", overview, create), Columns("2*,3*", browser, fields)),
            remove, discard, save, Act("关闭", () => Close()));
        query.TextChanging += (_, _) => Browse();
        order.SelectionChanged += (_, _) => Browse();
        filter.SelectionChanged += (_, _) => Browse();
        records.SelectionChanged += (_, _) => { if (!binding && !dirty) Present(Current); };
        foreach (var box in new[] { heading, group, tags, notes }) box.TextChanging += (_, _) => Edited();
        foreach (var box in new[] { source, due, paid }) box.SelectionChanged += (_, _) => Edited();
        resolved.Click += (_, _) =>
        {
            paidPanel.IsVisible = resolved.IsChecked == true;
            if (paidPanel.IsVisible && paid.SelectedIndex == 0 && board.Here != null) paid.SelectedItem = board.Here;
            Edited();
        };
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control)
            {
                e.Handled = true;
                if (dirty) await CommitAsync(Save);
            }
        };
        Closing += (_, args) =>
        {
            if (!dirty || args.Cancel) return;
            args.Cancel = true;
            if (confirmingClose) return;
            confirmingClose = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (await ConfirmAsync("关闭窗口", "尚有修改未保存。放弃这些修改并关闭？", "放弃修改"))
                    {
                        dirty = false;
                        Close();
                    }
                }
                catch (Exception e) { Status.Text = e.Message; }
                finally { confirmingClose = false; }
            });
        };
        Refresh(preferred);
    }

    private void Browse()
    {
        if (!binding && !dirty && order.SelectedIndex >= 0 && filter.SelectedIndex >= 0) Refresh(Current?.Id);
    }

    private void Refresh(string? select, bool reveal = false)
    {
        binding = true;
        var all = board.Rows(clue);
        var visible = board.Rows(clue, orders[order.SelectedIndex], filters[filter.SelectedIndex], query.Text ?? "");
        if (reveal && !visible.Any(row => row.Id == select))
        {
            filter.SelectedIndex = 0;
            query.Text = "";
            visible = board.Rows(clue, orders[order.SelectedIndex]);
        }
        records.ItemsSource = visible;
        records.SelectedItem = visible.FirstOrDefault(item => item.Id == select) ?? visible.FirstOrDefault();
        if (Current != null) records.ScrollIntoView(records.SelectedIndex);
        count.Text = $"{visible.Count} / {all.Count} 项";
        var here = board.Here == null ? "未选章节" : "当前　" + board.Here;
        int pending = all.Count(row => !row.Fields.Resolved);
        int alerts = all.Count(row => row.State is StoryState.Due or StoryState.Overdue);
        overview.Text = clue ? $"{pending} 条未回收　·　{alerts} 条到期或逾期　·　{here}" : $"{all.Count} 件事件　·　{here}";
        Present(Current);
    }

    private void Present(StoryItem? row, bool isNew = false)
    {
        binding = true;
        adding = isNew;
        fields.IsEnabled = isNew || row != null;
        var data = row?.Fields ?? new StoryFields("", Source: isNew ? board.Here?.Id : null);
        foreach (var (box, value) in new[] { (heading, data.Title), (group, data.Group), (tags, data.Tags), (notes, data.Content) })
        {
            box.IsUndoEnabled = false;
            box.Text = value;
            box.IsUndoEnabled = true;
        }
        void Fill(ComboBox combo, string? key)
        {
            List<StoryChapter> choices = [new("", 0, "未关联"), .. board.Chapters];
            var selected = key == null ? choices[0] : choices.Find(c => c.Id == key);
            if (selected == null) choices.Add(selected = new StoryChapter(key!, 0, "章节已删除，请重新选择"));
            combo.ItemsSource = choices;
            combo.SelectedItem = selected;
        }
        Fill(source, data.Source);
        Fill(due, data.Due);
        Fill(paid, data.Paid);
        paidPanel.IsVisible = data.Resolved;
        resolved.IsChecked = data.Resolved;
        binding = false;
        SetDirty(isNew);
    }

    private void Edited() { if (!binding) SetDirty(true); }

    private void SetDirty(bool value)
    {
        dirty = value;
        browser.IsEnabled = create.IsEnabled = !dirty;
        remove.IsEnabled = !dirty && Current != null;
        save.IsEnabled = discard.IsVisible = dirty;
        goSource.IsEnabled = !dirty && Current?.Source != null;
        goDue.IsEnabled = !dirty && Current?.Due != null;
        goPaid.IsEnabled = !dirty && Current?.Paid != null;
        bool sorted = order.SelectedIndex != 0 || filter.SelectedIndex != 0 || !string.IsNullOrWhiteSpace(query.Text);
        up.IsEnabled = !sorted && Current != null && records.SelectedIndex > 0;
        down.IsEnabled = !sorted && Current != null && records.SelectedIndex < records.ItemCount - 1;
        Status.Text = dirty ? "请保存或放弃修改后再切换记录。" : Current == null ? "没有匹配项，可新建记录。" :
            Current.State switch
            {
                StoryState.Broken => "原章节已删除或顺序有变，请重新选择。",
                StoryState.Due => "这条伏笔预计在本章回收。",
                StoryState.Overdue => "已超过预计回收章节。回收后请勾选「已回收」并保存。",
                _ => clue ? "到期提醒根据当前章和全书顺序计算。" : "故事日期支持年月日，也可用上移和下移调整顺序。"
            };
    }

    private void Add()
    {
        binding = true;
        records.SelectedIndex = -1;
        Present(null, true);
        heading.Focus();
    }

    private async Task Save()
    {
        if (!dirty || !adding && Current == null) return;
        static string? ChapterKey(ComboBox box) => box.SelectedItem is StoryChapter { Id.Length: > 0 } chapter ? chapter.Id : null;
        var data = new StoryFields(heading.Text ?? "", group.Text ?? "", tags.Text ?? "", notes.Text ?? "",
            ChapterKey(source), ChapterKey(due), resolved.IsChecked == true, ChapterKey(paid));
        var draft = project.CreateSaveSnapshot();
        var id = StoryPlanner.Save(draft, clue, adding ? null : Current!.Id, data);
        await Commit(draft, id);
    }

    private async Task Move(int step)
    {
        if (dirty || Current is not { } row) return;
        var draft = project.CreateSaveSnapshot();
        if (StoryPlanner.Move(draft, row.Id, step)) await Commit(draft, row.Id);
    }

    private async Task Delete()
    {
        if (dirty || Current is not { } row) return;
        if (!await ConfirmAsync("删除记录", $"删除「{row.Fields.Title}」？关联章节正文会保留。", "删除")) return;
        var draft = project.CreateSaveSnapshot();
        StoryPlanner.Delete(draft, row.Id);
        await Commit(draft, null);
    }

    private async Task Commit(NovelProject draft, string? select)
    {
        await commit(draft);
        project = draft;
        board = new StoryPlanner(project, chapterId);
        Refresh(select, select != null);
    }

    private void Jump(StoryChapter? chapter)
    {
        if (dirty || chapter == null) return;
        JumpId = chapter.Id;
        Finish();
    }
}
