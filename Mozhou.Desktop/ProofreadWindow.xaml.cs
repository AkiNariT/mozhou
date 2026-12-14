using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class ProofreadWindow : Window
{
    private NovelProject _book;
    private readonly string? _current;
    private readonly TextToolFiles _rules;
    private readonly Func<SearchHit, string, int, NovelProject?> _apply;
    private readonly HashSet<(string, string)> _ignored = [];
    private CancellationTokenSource? _scan;
    private List<ProofRow> _rows = [];
    public int Index { get; private set; }
    public SearchHit? Destination { get; private set; }

    internal ProofreadWindow(NovelProject book, string? current, TextToolFiles rules,
        Func<SearchHit, string, int, NovelProject?> apply)
    {
        InitializeComponent();
        _book = book; _current = current; _rules = rules; _apply = apply;
        Current.IsEnabled = current != null;
        Scope.SelectionChanged += async (_, _) => await ScanAsync();
        Category.SelectionChanged += (_, _) => Refresh();
        Replacement.TextChanged += (_, _) => UpdateFix();
        Loaded += async (_, _) => await ScanAsync();
        Closed += (_, _) => _scan?.Cancel();
    }

    internal async Task ScanAsync()
    {
        _scan?.Cancel();
        using var job = _scan = new CancellationTokenSource();
        var chapter = Scope.SelectedIndex == 1 ? _current : null;
        var book = _book; var raw = _rules.Text;
        Results.ItemsSource = null;
        ShowExcerpt(); UpdateFix(); Category.IsEnabled = false;
        Summary.Text = "正在检查章节正文…";
        List<ProofRow>? rows = null;
        string? error = null;
        try
        {
            rows = await Task.Run(() => TextTools.Proofread(book, TextTools.ParseRules(raw), chapter, job.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) { error = ex.Message; }
        await Dispatcher.InvokeAsync(() =>
        {
            if (_scan != job) return;
            _scan = null;
            if (job.IsCancellationRequested) return;
            Category.IsEnabled = true;
            _rows = rows ?? [];
            if (error != null) Summary.Text = error;
            else Refresh();
        });
    }

    private void Refresh()
    {
        var rows = _rows.Where(r => !_ignored.Contains((r.Hit.Id, r.Hit.Query)) &&
            (Category.SelectedIndex == 0 || (Category.SelectedIndex == 1) == (r.Suggestion.Length > 0))).ToList();
        Results.ItemsSource = rows;
        if (rows.Count > 0) Results.SelectedIndex = 0;
        Summary.Text = rows.Count == 0 ? "当前范围没有待检查项。" :
            $"{rows.Count:N0} 组　·　共 {rows.Sum(r => (long)r.Hit.Count):N0} 处　·　按章节与词条分组";
        if (_ignored.Count != 0) Summary.Text += $"　本次已忽略 {_ignored.Count:N0} 组";
    }

    private void SelectedRow(object sender, SelectionChangedEventArgs e)
    {
        Index = 0;
        Replacement.Text = (Results.SelectedItem as ProofRow)?.Suggestion ?? "";
        ShowExcerpt();
        UpdateFix();
    }

    private void ShowExcerpt()
    {
        var hit = (Results.SelectedItem as ProofRow)?.Hit;
        Position.Text = hit == null ? "未选择词条" : $"本章第 {Index + 1:N0} / {hit.Count:N0} 处";
        Excerpt.Text = hit?.Excerpt(Index) ?? "";
        Prev.IsEnabled = Index > 0;
        Next.IsEnabled = Index + 1 < hit?.Count;
        Jump.IsEnabled = Ignore.IsEnabled = Replacement.IsEnabled = hit != null;
    }

    private void UpdateFix() => Fix.IsEnabled = Results.SelectedItem is ProofRow row &&
        !string.IsNullOrWhiteSpace(Replacement.Text) && Replacement.Text != row.Hit.Query;

    private void Move(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not ProofRow row) return;
        Index = Math.Clamp(Index + (sender == Next ? 1 : -1), 0, row.Hit.Count - 1);
        ShowExcerpt();
    }

    private void IgnoreClick(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not ProofRow row) return;
        _ignored.Add((row.Hit.Id, row.Hit.Query));
        Refresh();
    }

    private void JumpClick(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not ProofRow row) return;
        Destination = row.Hit; DialogResult = true;
    }

    private async void FixClick(object sender, RoutedEventArgs e)
    {
        if (!Fix.IsEnabled || Results.SelectedItem is not ProofRow row) return;
        var text = Replacement.Text;
        if (MessageBox.Show(this, $"只修改并保存第 {row.Number} 章的这一处？\n\n{row.Hit.Excerpt(Index)}\n↓\n{row.Hit.Excerpt(Index, text)}\n\n可在创作工具中撤销最近一次替换。",
            "确认修改", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            var updated = _apply(row.Hit, text, Index);
            if (updated == null) { MessageBox.Show(this, "未能保存修改，请关闭检查窗口并查看书稿的保存状态。", "未修改"); return; }
            _book = updated;
            await ScanAsync();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "未修改"); }
    }

    private async void EditRules(object sender, RoutedEventArgs e)
    {
        var dialog = new ProofRulesWindow(_rules) { Owner = this, Icon = Icon };
        if (dialog.ShowDialog() != true) return;
        _ignored.Clear();
        await ScanAsync();
    }
}
