using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Mozhou.Core;
using Mozhou.Desktop;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private async Task AppendAiAnswer(ChatRecord answer)
    {
        if (!await FlushAsync()) return;
        var target = _project.Entries.FirstOrDefault(e => e.Id == answer.EntryId && e.Kind != ChapterDesk.Bin);
        if (target == null) { await Ui.Message(this, "原条目已删除，请将回答另存为笔记。"); return; }
        if (!await Ui.Confirm(this, $"把这段回答追加到「{target.Title}」末尾？")) return;
        if (!_project.Entries.Contains(target) || !_aiHistory.Rows.Contains(answer)) return;
        target.Content = target.Content.TrimEnd() + "\n\n" + answer.Text;
        target.UpdatedAt = DateTimeOffset.Now;
        Changed();
        RefreshBook();
        Navigate(target, target.Content.Length - answer.Text.Length, answer.Text.Length);
        await FlushAsync();
    }

    private Task RememberSelection() => RunAi(async token =>
    {
        var text = _editor.SelectedText;
        if (_entry == null || string.IsNullOrWhiteSpace(text))
        {
            await Ui.Message(this, "请先在章节或资料中选中需要长期记住的文字。");
            return;
        }
        await SaveAiNote(text, true, $"摘自「{FactExtraction.Clip(_entry.Title, 60)}」");
    });

    private async Task SaveAiNote(string text, bool memory, string origin)
    {
        if (string.IsNullOrWhiteSpace(text) || !await FlushAsync()) return;
        var label = memory ? "长期记忆" : "灵感笔记";
        var title = await Ui.Prompt(this, "保存为" + label, FactExtraction.Clip(text.Trim().ReplaceLineEndings(" "), 24));
        if (string.IsNullOrWhiteSpace(title)) return;
        var entry = ProjectContent.CreateEntry(memory ? "memory" : "note");
        entry.Title = title.Trim();
        entry.Content = text;
        entry.Summary = origin;
        _project.Entries.Add(entry);
        Changed();
        RefreshBook();
        if (!memory) Navigate(entry);
        if (await FlushAsync()) Status("已存为" + label);
    }

    private Task ExtractFacts() => RunAi(async token =>
    {
        if (_entry is not { } source || string.IsNullOrWhiteSpace(source.Content))
        {
            await Ui.Message(this, "请先打开要提取的章节或资料。可选中一段正文只分析该段。");
            return;
        }
        if (AiModel is not { } model || (_aiApi == null && _aiCodex?.IsConnected != true))
        {
            await Ui.Message(this, "请先连接 Codex 或启用自定义 API 并选择模型。");
            return;
        }
        var selection = _editor.SelectedText ?? "";
        if (selection.Length != 0 && string.IsNullOrWhiteSpace(selection))
        {
            await Ui.Message(this, "选区中没有可分析的文字。");
            return;
        }
        if (!await FlushAsync()) return;
        var request = FactExtraction.Prepare(source, selection);
        var scope = (selection.Length > 0 ? "选中文字" : "当前条目") + " · 仅发送下方内容，不附带其他资料与聊天记录。";
        if (request.Clipped) scope += $"\n内容较长，仅发送开头 {request.Source.Length:N0} 个字符。";
        if (!await ConfirmAiContent(request.Prompt, model, "确认发送并提取", scope)) return;
        _aiStatus.Text = "正在提取设定…";
        var answer = await GenerateAi(request.Prompt, model.Id, null, token);
        token.ThrowIfCancellationRequested();
        var candidates = FactExtraction.Parse(answer, request, _project);
        _aiStatus.Text = "提取完成";
        if (candidates.Count == 0)
        {
            await Ui.Message(this, "没有可新增的资料。已略过同类同名和缺少原文依据的条目。");
            return;
        }
        var selected = await ReviewAiFacts(candidates);
        token.ThrowIfCancellationRequested();
        if (selected.Count == 0 || !await FlushAsync()) return;
        // Generation is asynchronous. Never link a quote to a removed or revised source.
        if (!_project.Entries.Contains(source) || !source.Content.Contains(request.Source, StringComparison.Ordinal))
        {
            await Ui.Message(this, "原条目已变更，未写入。请对照当前内容重新提取。");
            return;
        }
        var added = FactExtraction.Append(_project, source, selected);
        if (added.Count == 0) { await Ui.Message(this, "同类同名的条目已经存在。"); return; }
        Changed();
        RefreshBook();
        if (await FlushAsync()) Status($"已保存 {added.Count} 项提取资料");
    });

    private async Task<List<ExtractedFact>> ReviewAiFacts(List<ExtractedFact> facts)
    {
        var window = AiDialog("核对人物、设定与长期记忆", 655, 610);
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(0, 14, 12, 14) };
        var save = Ui.Primary(AiButton("写入所选", () => window.Close(true)));
        var boxes = new List<CheckBox>();
        List<ExtractedFact> Selected() => boxes.Where(b => b.IsChecked == true).Select(b => (ExtractedFact)b.Tag!).ToList();
        void UpdateCount()
        {
            var count = Selected().Count;
            save.Content = $"写入所选（{count}/{facts.Count}）";
            save.IsEnabled = count != 0;
        }
        foreach (var fact in facts)
        {
            var details = Ui.Column(Ui.Label($"{fact.Label}   {fact.Title}", 15, true),
                AiLabel(fact.Content, 14), AiLabel($"原文   “{fact.Quote}”"));
            var box = new CheckBox { Tag = fact, Content = details, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            box.IsCheckedChanged += (_, _) => UpdateCount();
            boxes.Add(box);
            panel.Children.Add(box);
        }
        UpdateCount();
        var explanation = AiLabel("请对照原文勾选需要保留的资料。AI 可能理解有误。同类同名条目和无法核对的引文已略过。", 14);
        var layout = AiLayout(explanation, new ScrollViewer { Content = panel },
            AiActions(AiButton("取消", () => window.Close(false)), save));
        layout.Margin = new Thickness(22);
        window.Content = layout;
        return await window.ShowDialog<bool>(this) ? Selected() : [];
    }
}
