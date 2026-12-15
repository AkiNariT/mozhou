using Avalonia.Controls;
using Avalonia.Input;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class SearchTool : ToolWindow
{
    private sealed class Row(SearchHit hit)
    {
        public readonly SearchHit Hit = hit;
        public bool Included = true;
    }

    private readonly TextBox query = Input("查找文字");
    private readonly TextBox replacement = Input("替换为（留空即删除匹配的文字）");
    private readonly CheckBox match = new() { Content = "区分大小写" };
    private readonly ComboBox scope = Options(["全部章节正文", "所有可编辑文字", "章节含标题与分类", "仅创作资料与关系"]);
    private readonly ListBox results;
    private readonly TextBlock original = Label(), preview = Label(), location = Label();
    private readonly Button jump, changeOne, changeAll;
    private readonly NovelProject book;
    private readonly Func<IReadOnlyList<SearchHit>, string, int?, Task> save;
    private List<Row> rows = [];
    private int occurrence;
    internal SearchHit? Destination { get; private set; }
    internal int Occurrence => occurrence;

    public SearchTool(NovelProject book, string selected, bool replace,
        Func<IReadOnlyList<SearchHit>, string, int?, Task> save) : base(replace ? "全书替换" : "全书查找")
    {
        this.book = book;
        this.save = save;
        results = List<Row>(Card);
        query.Text = selected;
        var find = Act("查找", async () => await FindAsync(), true);
        jump = Act("定位原文", Jump);
        changeOne = Submit("替换此处", () => ApplyAsync(true));
        changeAll = Submit("替换勾选项", () => ApplyAsync(false), true);
        var search = Columns("*,200,Auto,Auto", query, scope, match, find);
        var selection = Columns("*,Auto,Auto", replacement, Act("全选", () => SetAll(true)), Act("全不选", () => SetAll(false)));
        var step = Columns("*,Auto,Auto,Auto", location, Act("上一处", () => Step(-1)), Act("下一处", () => Step(1)), jump);
        original.MaxLines = preview.MaxLines = 4;
        LayoutBody(Rows("Auto,Auto,*,Auto,Auto,Auto", search, selection, results, step, original, preview),
            changeOne, changeAll, Act("关闭", () => Close()));
        query.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await FindAsync(); } };
        query.TextChanging += (_, _) => Reset();
        scope.SelectionChanged += (_, _) => Reset();
        match.Click += (_, _) => Reset();
        replacement.TextChanging += (_, _) => RefreshPreview();
        results.SelectionChanged += (_, _) => { occurrence = 0; RefreshPreview(); };
        Reset();
        Opened += async (_, _) => { query.Focus(); query.SelectAll(); if (selected.Length > 0) await FindAsync(); };
    }

    private Control Card(Row row)
    {
        var include = new CheckBox { IsChecked = row.Included };
        include.Click += (_, _) =>
        {
            row.Included = include.IsChecked == true;
            results.SelectedItem = row;
            Summary();
        };
        var h = row.Hit;
        string kind = h.Kind switch
        {
            "chapter" => "章节", "character" => "人设", "outline" => "大纲", "world" => "世界观",
            "memory" => "长期记忆", "timeline" => "时间线", "foreshadow" => "伏笔", "book" => "小说",
            "relation" => "人物关系", _ => "笔记"
        };
        string field = h.Field switch
        {
            TextPart.Title => "标题", TextPart.Summary => "摘要", TextPart.Tags => "标签", TextPart.Group => "分卷 / 分类",
            TextPart.BookTitle => "书名", TextPart.Description => "简介", TextPart.RelationNote => "说明",
            TextPart.Label => "关系名称", _ => "正文"
        };
        return Columns("Auto,*,Auto", include,
            Rows("Auto,Auto", Label($"{kind}　{h.Heading}　·　{field}"), Label(h.Excerpt(0), 13)),
            Label($"{h.Count:N0} 处"));
    }

    private void Reset()
    {
        CancelScan();
        results.ItemsSource = rows = [];
        Status.Text = "输入文字并查找。每行对应一个字段，可单独取消勾选。";
        changeAll.IsEnabled = false;
        RefreshPreview();
    }

    internal Task FindAsync()
    {
        Reset();
        if (query.Text is not { Length: > 0 } text) { query.Focus(); return Task.CompletedTask; }
        var area = (SearchArea)scope.SelectedIndex;
        bool sensitive = match.IsChecked == true;
        return ScanAsync("正在查找…", token => BookSearch.Find(book, text, area, sensitive, token)
            .Select(hit => new Row(hit)).ToList(), found =>
        {
            results.ItemsSource = rows = found;
            if (rows.Count != 0) results.SelectedIndex = 0;
            Summary();
        });
    }

    private void Summary()
    {
        int count = rows.Sum(r => r.Hit.Count), chosen = rows.Where(r => r.Included).Sum(r => r.Hit.Count);
        Status.Text = count == 0 ? "未找到匹配文字，请更换查找范围。" :
            $"共 {count:N0} 处　·　{rows.Count:N0} 个字段　·　已勾选 {chosen:N0} 处";
        changeAll.IsEnabled = chosen > 0;
    }

    private void SetAll(bool value)
    {
        var index = results.SelectedIndex;
        int previous = occurrence;
        foreach (var row in rows) row.Included = value;
        results.ItemsSource = rows.ToList();
        results.SelectedIndex = index;
        occurrence = previous;
        Summary();
        RefreshPreview();
    }

    internal void Step(int direction)
    {
        if (results.SelectedItem is not Row row) return;
        int next = occurrence + direction;
        if (next < 0 || next >= row.Hit.Count)
        {
            int i = (results.SelectedIndex + direction + rows.Count) % rows.Count;
            results.SelectedIndex = i;
            results.ScrollIntoView(i);
            occurrence = direction > 0 ? 0 : rows[i].Hit.Count - 1;
        }
        else occurrence = next;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var hit = (results.SelectedItem as Row)?.Hit;
        jump.IsEnabled = hit != null && hit.Kind is not ("book" or "relation");
        changeOne.IsEnabled = hit != null;
        location.Text = hit == null ? "替换预览" : $"字段内第 {occurrence + 1:N0} / {hit.Count:N0} 处";
        var value = replacement.Text ?? "";
        original.Text = hit == null ? "选中一行即可预览替换结果。" : "原文　" + hit.Excerpt(occurrence);
        preview.Text = hit == null ? "" : (value.Length == 0 ? "删除　" : "改为　") + hit.Excerpt(occurrence, value);
    }

    private void Jump()
    {
        if (results.SelectedItem is not Row row || !jump.IsEnabled) return;
        Destination = row.Hit;
        Finish();
    }

    private async Task ApplyAsync(bool single)
    {
        var hits = single ? results.SelectedItem is Row row ? [row.Hit] : new List<SearchHit>() :
            rows.Where(r => r.Included).Select(r => r.Hit).ToList();
        if (hits.Count == 0) return;
        var value = replacement.Text ?? "";
        static string Short(string s) => s.Length < 65 ? s : s[..63] + "…";
        string action = value == "" ? $"删除「{Short(hits[0].Query)}」" : $"将「{Short(hits[0].Query)}」改为「{Short(value)}」";
        int count = single ? 1 : hits.Sum(h => h.Count);
        if (!await ConfirmAsync("确认替换", $"{action}，共涉及 {hits.Count} 个字段、{count:N0} 处。\n\n确认后会保存整本书，可从创作工具撤销最近一次替换。", "替换并保存")) return;
        await save(hits, value, single ? occurrence : null);
        Finish();
    }
}
