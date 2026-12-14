using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;
public partial class BookSearchWindow : Window
{
    internal sealed class Row(SearchHit hit)
    {
        public SearchHit Hit { get; } = hit;
        public bool Include { get; set; } = true;
        public string Name { get; } = $"{KindName(hit.Kind)}  /  {hit.Heading}  ·  {FieldName(hit.Field)}";
        public string Sample { get; } = hit.Excerpt(0);
        public string CountText { get; } = $"{hit.Count:N0} 处";
    }
    private static string KindName(string kind) => kind switch
    {
        "chapter" => "正文", "character" => "人设", "outline" => "大纲", "world" => "世界观",
        "memory" => "长期记忆", "timeline" => "时间线", "foreshadow" => "伏笔", "book" => "小说",
        "relation" => "人物关系", _ => "笔记"
    };
    private static string FieldName(TextPart part) => part switch
    {
        TextPart.Title => "标题", TextPart.Summary => "摘要", TextPart.Tags => "标签", TextPart.Group => "分卷 / 分类",
        TextPart.BookTitle => "书名", TextPart.Description => "简介", TextPart.RelationNote => "说明",
        TextPart.Label => "关系名称", _ => "正文"
    };

    private readonly NovelProject book;
    private List<Row> rows = [];
    private CancellationTokenSource? job;
    private int index;
    internal SearchHit? Destination { get; private set; }
    internal int Occurrence => index;
    internal IReadOnlyList<SearchHit> Chosen { get; private set; } = [];
    internal int? SingleIndex { get; private set; }
    internal BookSearchWindow(NovelProject book, string selection)
    {
        this.book = book;
        InitializeComponent();
        Area.ItemsSource = new[] { "全部章节正文", "所有可编辑文字", "章节含标题与分类", "仅创作资料与关系" };
        Area.SelectedIndex = 0;
        Query.Text = selection;
        Query.TextChanged += (_,_) => Reset();
        Area.SelectionChanged += (_,_) => Reset();
        MatchCase.Click += (_,_) => Reset();
        Replacement.TextChanged += (_,_) => RefreshPreview();
        Closed += (_,_) => job?.Cancel();
        Loaded += async (_,_) => { Query.Focus(); Query.SelectAll(); if (Query.Text.Length > 0) await SearchAsync(); };
        Reset();
    }
    private void Reset()
    {
        job?.Cancel(); rows = []; Results.ItemsSource = rows;
        Summary.Text = "输入文字并查找。每行对应一个字段，可单独取消勾选。";
        RefreshPreview();
    }
    private async void FindClick(object sender, RoutedEventArgs e) => await SearchAsync();
    internal async Task SearchAsync()
    {
        Reset();
        if (Query.Text.Length == 0) { Query.Focus(); return; }
        var area = (SearchArea)Area.SelectedIndex;
        var query = Query.Text; bool match = MatchCase.IsChecked == true;
        using var request = new CancellationTokenSource(); job = request;
        Summary.Text = "正在查找…";
        List<Row>? found = null;
        string? failure = null;
        try
        {
            found = await Task.Run(() => BookSearch.Find(book, query, area, match, request.Token)
                .Select(x => new Row(x)).ToList(), request.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { failure = ex.Message; }
        await Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(job, request)) return;
            job = null;
            if (request.IsCancellationRequested) return;
            if (found == null) { Summary.Text = "查找失败 " + failure; return; }
            rows = found; Results.ItemsSource = rows;
            if (rows.Count > 0) Results.SelectedIndex = 0;
            UpdateSummary(); RefreshPreview();
        });
    }
    private void UpdateSummary()
    {
        int hits = rows.Sum(x => x.Hit.Count), chosen = rows.Where(x => x.Include).Sum(x => x.Hit.Count);
        Summary.Text = hits == 0 ? "没有找到匹配的文字，可更换查找范围。" :
            $"共 {hits:N0} 处 · {rows.Count:N0} 个字段 · 已勾选 {chosen:N0} 处";
        ApplyButton.IsEnabled = chosen > 0;
    }
    private void SetAll(bool value)
    {
        foreach (var row in rows) row.Include = value;
        Results.Items.Refresh(); UpdateSummary();
    }
    private void SelectAllClick(object sender, RoutedEventArgs e) => SetAll(true);
    private void SelectNoneClick(object sender, RoutedEventArgs e) => SetAll(false);
    private void ToggleRow(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: Row row } box) { row.Include = box.IsChecked == true; Results.SelectedItem = row; }
        UpdateSummary();
    }
    private void SelectedRow(object sender, SelectionChangedEventArgs e) { index = 0; RefreshPreview(); }
    private void NextClick(object sender, RoutedEventArgs e) => Step(1);
    private void PrevClick(object sender, RoutedEventArgs e) => Step(-1);
    internal void Step(int direction)
    {
        if (Results.SelectedItem is not Row row) return;
        int next = index + direction;
        if (next < 0 || next >= row.Hit.Count)
        {
            int newRow = (Results.SelectedIndex + direction + rows.Count) % rows.Count;
            Results.SelectedIndex = newRow; Results.ScrollIntoView(rows[newRow]);
            index = direction > 0 ? 0 : rows[newRow].Hit.Count - 1;
        }
        else index = next;
        RefreshPreview();
    }
    private void RefreshPreview()
    {
        if (WhereLabel == null) return;
        if (Results.SelectedItem is not Row row)
        {
            WhereLabel.Text = "替换预览";
            Original.Text = "选中一行，查看原文和修改后的片段。"; Preview.Text = "替换内容留空时会删除匹配文字。";
            GoButton.IsEnabled = OneButton.IsEnabled = false;
            if (rows.Count == 0) ApplyButton.IsEnabled = false;
            return;
        }
        var hit = row.Hit;
        WhereLabel.Text = $"字段内第 {index + 1:N0} / {hit.Count:N0} 处 · 【 】标出匹配位置";
        Original.Text = "原文　" + hit.Excerpt(index);
        Preview.Text = (Replacement.Text.Length == 0 ? "删除　" : "改为　") + hit.Excerpt(index, Replacement.Text);
        OneButton.IsEnabled = true;
        GoButton.IsEnabled = hit.Kind is not ("book" or "relation");
    }
    private void GoClick(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is Row row) { Destination = row.Hit; DialogResult = true; }
    }
    private void ReplaceSingleClick(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is Row row) Confirm([row.Hit], index);
    }
    private void ReplaceCheckedClick(object sender, RoutedEventArgs e) =>
        Confirm(rows.Where(r => r.Include).Select(r => r.Hit).ToList(), null);
    private void Confirm(List<SearchHit> selected, int? occurrence)
    {
        if (selected.Count == 0) return;
        static string Short(string text) => text.Length <= 64 ? text : text[..63] + "…";
        var action = Replacement.Text == "" ? $"删除「{Short(Query.Text)}」" :
            $"把「{Short(Query.Text)}」替换为「{Short(Replacement.Text)}」";
        var count = occurrence == null ? selected.Sum(h => h.Count) : 1;
        var prompt = $"将{action}，涉及 {selected.Count:N0} 个字段、{count:N0} 处。\n\n确认后将保存整本书。可用“创作工具”撤销，或从历史版本恢复。";
        if (MessageBox.Show(this,prompt,"确认替换",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Chosen = selected; SingleIndex = occurrence; DialogResult = true;
    }
}
