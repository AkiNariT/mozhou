using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class ProofTool : ToolWindow
{
    private NovelProject book;
    private readonly string? current;
    private readonly TextToolFiles rules;
    private readonly Func<SearchHit, string, int, Task<NovelProject>> apply;
    private readonly HashSet<(string, string)> ignored = [];
    private List<ProofRow> rows = [];
    private readonly ComboBox scope, category = Options(["全部词条", "疑似错词", "敏感词"]);
    private readonly ListBox results = List<ProofRow>(row => Rows("Auto,Auto", Label(row.Caption, 16), Label(row.Detail, 13)));
    private readonly TextBlock excerpt = Label(), position = Label();
    private readonly TextBox replacement = Input("替换为");
    private readonly Button prev, next, jump, ignore, fix;
    private ProofRow? Current => results.SelectedItem as ProofRow;
    internal SearchHit? Destination { get; private set; }
    internal int Occurrence { get; private set; }

    public ProofTool(NovelProject book, string? current, TextToolFiles rules,
        Func<SearchHit, string, int, Task<NovelProject>> apply) : base("敏感词与错别字检查")
    {
        this.book = book;
        this.current = current;
        this.rules = rules;
        this.apply = apply;
        scope = Options(current == null ? ["全书正文"] : ["全书正文", "当前章节"]);
        prev = Act("上一处", () => { Occurrence--; Update(); });
        next = Act("下一处", () => { Occurrence++; Update(); });
        jump = Act("定位原文", () => { Destination = Current?.Hit; Finish(); });
        ignore = Act("忽略本组", () =>
        {
            if (Current is not { } row) return;
            ignored.Add((row.Hit.Id, row.Hit.Query));
            Refresh();
        });
        fix = Submit("修改此处", FixAsync, true);
        var edit = Submit("编辑词表", async () =>
        {
            if (!await new RulesTool(rules).ShowDialog<bool>(this)) return;
            ignored.Clear();
            await ScanBook();
        });
        LayoutBody(Rows("Auto,Auto,*,Auto,Auto,Auto",
            Columns("*,*,Auto", scope, category, edit),
            Label("按本机词表检查章节正文，建议仅供参考。可修改单处，或忽略本次检查中的整组词条。", 13),
            results, Columns("*,Auto,Auto,Auto", position, prev, next, jump),
            excerpt, Columns("*,Auto,Auto", replacement, ignore, fix)), Act("关闭", () => Close()));
        scope.SelectionChanged += async (_, _) => await ScanBook();
        category.SelectionChanged += (_, _) => Refresh();
        results.SelectionChanged += (_, _) =>
        {
            Occurrence = 0;
            replacement.Text = Current?.Suggestion ?? "";
            Update();
        };
        replacement.TextChanging += (_, _) => Update();
        Opened += async (_, _) => await ScanBook();
    }

    internal Task ScanBook()
    {
        var snapshot = book;
        var raw = rules.Text;
        var chapter = scope.SelectedIndex == 1 ? current : null;
        results.ItemsSource = null;
        rows = [];
        Update();
        return ScanAsync("正在检查章节正文…",
            token => TextTools.Proofread(snapshot, TextTools.ParseRules(raw), chapter, token),
            found => { rows = found; Refresh(); });
    }

    private void Refresh()
    {
        var filtered = rows.Where(r => !ignored.Contains((r.Hit.Id, r.Hit.Query)) &&
            (category.SelectedIndex == 0 || (category.SelectedIndex == 1) == (r.Suggestion.Length > 0))).ToList();
        results.ItemsSource = filtered;
        if (filtered.Count > 0) results.SelectedIndex = 0;
        Status.Text = filtered.Count == 0 ? "当前范围没有待检查项。" :
            $"{filtered.Count:N0} 组　·　共 {filtered.Sum(r => (long)r.Hit.Count):N0} 处";
        if (ignored.Count > 0) Status.Text += $"　·　已忽略 {ignored.Count:N0} 组";
        Update();
    }

    private void Update()
    {
        var hit = Current?.Hit;
        position.Text = hit == null ? "未选择词条" : $"本章第 {Occurrence + 1:N0} / {hit.Count:N0} 处";
        excerpt.Text = hit?.Excerpt(Occurrence) ?? "";
        prev.IsEnabled = Occurrence > 0;
        next.IsEnabled = Occurrence + 1 < hit?.Count;
        jump.IsEnabled = ignore.IsEnabled = replacement.IsEnabled = hit != null;
        fix.IsEnabled = hit != null && !string.IsNullOrWhiteSpace(replacement.Text) && replacement.Text != hit.Query;
    }

    private async Task FixAsync()
    {
        if (Current is not { } row || replacement.Text is not { } value) return;
        int index = Occurrence;
        if (!await ConfirmAsync("确认修改", $"仅修改并保存第 {row.Number} 章的这一处？\n\n{row.Hit.Excerpt(index)}\n↓\n{row.Hit.Excerpt(index, value)}\n\n可在创作工具中撤销最近一次替换。", "修改并保存")) return;
        book = await apply(row.Hit, value, index);
        await ScanBook();
    }
}

internal sealed class RulesTool : ToolWindow
{
    private readonly TextBox editor;
    public RulesTool(TextToolFiles file) : base("本机校对词表", 680, 585)
    {
        editor = new TextBox { Text = file.Text, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap };
        var import = Submit("追加词表", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "追加 UTF-8 文本词表", FileTypeFilter = [FilePickerFileTypes.TextPlain]
            });
            if (files.Count == 0) return;
            using var selected = files[0];
            var path = selected.TryGetLocalPath() ?? throw new IOException("请选择本机文本文件。");
            var merged = editor.Text + "\n" + TextToolFiles.ReadText(path);
            TextTools.ParseRules(merged);
            editor.Text = merged;
            editor.CaretIndex = merged.Length;
            Status.Text = "已追加，保存后生效。";
        });
        var reset = Submit("还原内置词表", async () =>
        {
            if (await ConfirmAsync("还原词表", "用内置词表替换当前列表？保存后才会生效。", "还原"))
                editor.Text = TextTools.DefaultRules;
        });
        var save = Submit("保存词表", () =>
        {
            var text = editor.Text ?? "";
            TextTools.ParseRules(text);
            file.Save(text);
            Finish();
            return Task.CompletedTask;
        }, true);
        LayoutBody(Rows("Auto,*", Label("每行填写一个敏感词，或用「错词=>建议」指定替换建议。重复词以最后一条为准。"), editor),
            import, reset, Act("取消", () => Close()), save);
    }
}
