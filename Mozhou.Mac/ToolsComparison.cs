using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class ComparisonTool : ToolWindow
{
    private readonly ProjectStore store;
    private readonly IReadOnlyList<ChapterText> current;
    private readonly IReadOnlyList<string> names;
    private readonly ComboBox left, right, chapter = Options([]);
    private readonly ListBox changes = List<ChapterLine>(RenderLine);
    private readonly CheckBox changedOnly = new() { Content = "仅看差异" };
    private readonly Button prev, next, copyLeft, copyRight;
    private readonly SemaphoreSlim reader = new(1, 1);
    private List<ChapterLine> lines = [];
    private ChapterPair? pair;
    private string? preferred;
    private bool binding;

    public ComparisonTool(ProjectStore store, NovelProject book, string? preferred)
        : base("章节历史对比", 1030, 700)
    {
        this.store = store;
        this.preferred = preferred;
        current = ChapterReview.Capture(book);
        names = store.ListHistory();
        string[] versions = ["当前稿", .. names.Select((n, i) => $"{i + 1:D2}　{HistoryLabel(n)}")];
        left = Options(versions);
        right = Options(versions);
        if (names.Count != 0) left.SelectedIndex = 1;
        var swap = Act("交换", async () =>
        {
            binding = true;
            (left.SelectedIndex, right.SelectedIndex) = (right.SelectedIndex, left.SelectedIndex);
            binding = false;
            await ReloadAsync();
        });
        prev = Act("上一处", () => Step(-1));
        next = Act("下一处", () => Step(1));
        copyLeft = Submit("复制左侧正文", () => CopyAsync(pair?.Left));
        copyRight = Submit("复制右侧正文", () => CopyAsync(pair?.Right));
        LayoutBody(Rows("Auto,Auto,Auto,*", Columns("*,Auto,*", left, swap, right),
            Columns("*,Auto,Auto,Auto", chapter, changedOnly, prev, next),
            Columns("*,*", Label("左侧 · 原文"), Label("右侧 · 改文")), changes), copyLeft, copyRight, Act("关闭", () => Close()));
        left.SelectionChanged += async (_, _) => { if (!binding) await ReloadAsync(); };
        right.SelectionChanged += async (_, _) => { if (!binding) await ReloadAsync(); };
        chapter.SelectionChanged += async (_, _) =>
        {
            if (!binding && chapter.SelectedItem is ChapterPair selected) await ReloadAsync(selected);
        };
        changedOnly.Click += (_, _) => Present();
        Opened += async (_, _) => await ReloadAsync();
    }

    internal static string HistoryLabel(string name)
    {
        var file = Path.GetFileName(name);
        const string prefix = "project-", format = "yyyyMMdd-HHmmss-fffffff";
        if (file.StartsWith(prefix, StringComparison.Ordinal) && file.Length >= prefix.Length + format.Length &&
            DateTimeOffset.TryParseExact(file.AsSpan(prefix.Length, format.Length), format, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var utc))
            return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        return file;
    }

    private static Control RenderLine(ChapterLine line)
    {
        Control Side(string label, string? text, string mark, bool before)
        {
            var color = before ? "#27DC5A53" : "#28269976";
            var body = Label();
            if (text != null && line.Changed)
            {
                body.Inlines!.Add(new Run(line.Prefix));
                body.Inlines.Add(new Run(mark) { FontWeight = FontWeight.Bold, Background = Brush.Parse(before ? "#58DC5A53" : "#58269976") });
                body.Inlines.Add(new Run(line.Suffix));
            }
            else body.Text = text ?? "";
            return new Border
            {
                Background = line.Changed && text != null ? Brush.Parse(color) : null,
                Padding = new Thickness(6, 5),
                Child = Columns("46,*", Label(label, 12), body)
            };
        }
        return Columns("*,*", Side(line.OldLabel, line.Before, line.OldMark, true), Side(line.NewLabel, line.After, line.NewMark, false));
    }

    internal Task ReloadAsync(ChapterPair? selected = null)
    {
        var a = left.SelectedIndex;
        var b = right.SelectedIndex;
        var id = selected?.Id ?? preferred;
        lines = [];
        changes.ItemsSource = null;
        pair = null;
        changedOnly.IsEnabled = prev.IsEnabled = next.IsEnabled = copyLeft.IsEnabled = copyRight.IsEnabled = false;
        if (selected == null)
        {
            binding = true;
            chapter.ItemsSource = null;
            binding = false;
        }
        if (a < 0 || b < 0) { CancelScan(); return Task.CompletedTask; }
        return ScanAsync("正在比对章节…", token =>
        {
            List<ChapterPair>? pairs = null;
            var chosen = selected;
            if (chosen == null)
            {
                IReadOnlyList<ChapterText> Read(int version) => version == 0 ? current : store.ReadChapterHistory(names[version - 1]);
                reader.Wait(token);
                try
                {
                    var before = Read(a);
                    token.ThrowIfCancellationRequested();
                    pairs = ChapterReview.Pair(before, a == b ? before : Read(b));
                }
                finally { reader.Release(); }
                chosen = pairs.Find(p => p.Id == id) ?? pairs.Find(p => p.State != "相同") ?? pairs.FirstOrDefault();
            }
            var result = chosen == null ? [] : ChapterReview.Compare(chosen, token);
            return (pairs, chosen, result);
        }, result =>
        {
            var (pairs, chosen, compared) = result;
            if (chosen == null) { Status.Text = "两个版本均无章节。"; return; }
            if (pairs != null)
            {
                binding = true;
                chapter.ItemsSource = pairs;
                chapter.SelectedItem = chosen;
                binding = false;
            }
            preferred = chosen.Id;
            pair = chosen;
            lines = compared;
            Present();
        });
    }

    private void Present()
    {
        if (pair == null) return;
        var changed = lines.Where(l => l.Changed).ToList();
        changes.ItemsSource = changedOnly.IsChecked == true ? changed : lines;
        if (changes.ItemCount > 0) changes.ScrollIntoView(0);
        next.IsEnabled = prev.IsEnabled = changed.Count != 0;
        copyLeft.IsEnabled = pair.Left != null;
        copyRight.IsEnabled = pair.Right != null;
        changedOnly.IsEnabled = true;
        Status.Text = names.Count == 0 ? "暂无归档，再次保存后可与当前稿对比。" :
            changed.Count == 0 ? "两个版本的章节内容相同。" : $"{pair.State}　·　{changed.Count:N0} 处差异";
    }

    private void Step(int direction)
    {
        int count = changes.ItemCount, at = changes.SelectedIndex;
        if (at < 0 && direction < 0) at = 0;
        for (int i = 0; i < count; i++)
        {
            at = (at + direction + count) % count;
            if (changes.Items[at] is not ChapterLine { Changed: true }) continue;
            changes.SelectedIndex = at;
            changes.ScrollIntoView(at);
            return;
        }
    }

    private async Task CopyAsync(ChapterText? text)
    {
        if (text == null) return;
        if (text.Content.Length == 0) { Status.Text = "此版章节正文为空。"; return; }
        if (Clipboard == null) throw new InvalidOperationException("当前无法访问剪贴板。");
        await Clipboard.SetTextAsync(text.Content);
        Status.Text = $"已复制「{text.Title}」的章节正文";
    }
}
