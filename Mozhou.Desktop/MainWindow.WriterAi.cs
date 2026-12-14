using System.Windows;
using System.Windows.Media;
using Mozhou.Codex;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private async void ExtractFactsClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects()) return;
        if (_section == "graph" || _selected is not { } source || string.IsNullOrWhiteSpace(source.Content))
        {
            MessageBox.Show(this, "请先打开要提取的章节或资料。选中一段正文即可只分析这一段。", "提取人物与设定");
            return;
        }
        var api = _api;
        var client = _codex;
        if ((api == null && client?.IsConnected != true) || ModelPicker.SelectedItem is not CodexModel model)
        {
            MessageBox.Show(this, "请先在右侧创作搭档中连接 Codex 或配置 API，并选择模型。", "提取人物与设定");
            return;
        }
        var selection = ContentBox.SelectedText;
        if (selection.Length > 0 && string.IsNullOrWhiteSpace(selection))
        {
            MessageBox.Show(this, "选区内没有可分析的文字。", "提取人物与设定");
            return;
        }
        if (!Flush()) return;
        var request = FactExtraction.Prepare(source, selection);
        var scope = selection.Length > 0 ? "选中文字" : "当前条目";
        // The modal owns cancellation and keeps the author on the source project through review.
        var dialog = new FactExtractionWindow(_project, request, scope,
            (prompt, ct) => api == null ? client!.GenerateAsync(prompt, model.Id, null, ct)
                : api.Client.GenerateAsync(prompt, model.Id, null, ct),
            selected => SaveExtractedFacts(source, selected)) { Owner = this, Icon = Icon };
        if (api != null)
        {
            dialog.ExtractAction.Content = "确认发送并提取";
            dialog.Explanation.Text = $"{scope} · 仅发送下方内容，服务可能收费。\n" + api.Target(model.Id);
        }
        dialog.ShowDialog();
        if (client is { IsConnected: false } && ReferenceEquals(client, _codex))
        {
            ConnectionStatus.Text = "● 已断开，请重新连接"; ConnectionStatus.ToolTip = null;
            ConnectionStatus.Foreground = (Brush)FindResource("Muted");
            AiStatus.Text = "请重新连接";
            await DisconnectCodexAsync();
        }
    }

    internal bool SaveExtractedFacts(NovelEntry source, IReadOnlyList<ExtractedFact> selected)
    {
        if (!_project.Entries.Contains(source) || selected.Count == 0 || !Flush()) return false;
        var candidate = _project.CreateSaveSnapshot();
        var added = FactExtraction.Append(candidate, source, selected);
        return added.Count > 0 && CommitToolProject(candidate, $"● 已保存 {added.Count} 项提取资料");
    }

    private void RememberSelectionClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects()) return;
        if (_section == "graph" || _selected == null || string.IsNullOrWhiteSpace(ContentBox.SelectedText))
        {
            MessageBox.Show(this, "请先在正文或资料中选中需要长期记住的文字。", "存为长期记忆");
            return;
        }
        RememberText(ContentBox.SelectedText, $"摘自「{FactExtraction.Clip(_selected.Title, 60)}」");
    }

    private void RememberText(string content, string origin)
    {
        if (_store == null || !CanSwitchProjects() || string.IsNullOrWhiteSpace(content) || !Flush()) return;
        var title = Dialogs.Input(this, "存为长期记忆", "记忆标题 · 勾选「检索全书与长期记忆」后可引用",
            FactExtraction.Clip(content.Trim().ReplaceLineEndings(" "), 24));
        if (string.IsNullOrWhiteSpace(title)) return;
        var candidate = _project.CreateSaveSnapshot();
        var memory = ProjectContent.CreateEntry("memory");
        memory.Title = title.Trim(); memory.Content = content; memory.Summary = origin;
        candidate.Entries.Add(memory);
        CommitToolProject(candidate, "● 已存为长期记忆");
    }
}
