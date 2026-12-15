using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mozhou.Codex;
using Mozhou.Core;
using Mozhou.Desktop;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private readonly AiHistory _aiHistory = new();
    private readonly StackPanel _aiCards = new() { Spacing = 10 };
    private readonly ScrollViewer _aiScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBox _aiPrompt = new()
    {
        Watermark = "描述创作想法…   ⌘ ↵ 发送", AcceptsReturn = true, MinHeight = 66, MaxHeight = 135,
        TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, FontSize = 13
    };
    private readonly CheckBox _aiSettings = new() { Content = "附带人物、大纲与世界观", IsChecked = true, MinHeight = 26, FontSize = 12 };
    private readonly CheckBox _aiRecall = new() { Content = "检索全书与长期记忆", MinHeight = 26, FontSize = 12 };
    private readonly ComboBox _aiPicker = new() { Name = "ModelPicker", HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
    private readonly TextBlock _aiCaption = AiLabel("Codex · 共用现有账号额度");
    private readonly TextBlock _aiStatus = AiLabel("尚未连接");
    private Button _aiSend = null!, _aiConnect = null!, _aiStop = null!;
    private AiPreferences _aiPreferences = new(null, null, []);
    private ApiSession? _aiApi;
    private CodexClient? _aiCodex;
    private IReadOnlyList<CodexModel> _aiModels = [];
    private ProjectStore? _aiOwner;
    private CancellationTokenSource? _aiPending;
    private bool _aiDirty, _aiDamaged;
    private bool AiBusy => _aiPending != null;
    private CodexModel? AiModel => _aiPicker.SelectedIndex is var index && index >= 0 && index < _aiModels.Count
        ? _aiModels[index] : null;

    private static TextBlock AiLabel(string text, double size = 12) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };

    private static Button AiButton(string text, Action action)
    {
        var button = Ui.Button(text, action);
        button.FontSize = 12;
        button.Padding = new Thickness(8, 4);
        button.MinHeight = 26;
        button.Margin = new Thickness(0, 0, 5, 4);
        return button;
    }

    private static WrapPanel AiActions(params Control[] items)
    {
        var controls = new WrapPanel();
        foreach (var item in items) controls.Children.Add(item);
        return controls;
    }

    private static TextBox AiReadOnly(string text) => new()
    {
        Text = text, IsReadOnly = true, IsUndoEnabled = false, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        FontSize = 13, VerticalContentAlignment = VerticalAlignment.Top
    };

    private static DockPanel AiLayout(Control top, Control center, Control bottom)
    {
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        return new DockPanel { Children = { top, bottom, center } };
    }

    private Control BuildAssistant()
    {
        _aiConnect = AiButton("连接 Codex", () => _ = _aiApi == null ? RunAi(ConnectCodex) : OpenApiSettings());
        _aiSend = Ui.Primary(AiButton("发送 ↑", () => _ = RunAi(SendAi)));
        _aiSend.Name = "AssistantSend";
        _aiStop = AiButton("停止", StopAssistant);
        _aiPrompt.Name = "AssistantPrompt";
        _aiPrompt.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
            {
                e.Handled = true;
                _ = RunAi(SendAi);
            }
        };
        _aiPicker.SelectionChanged += (_, _) => UpdateAiControls();
        _aiScroll.Content = _aiCards;
        var title = AiLabel("创作搭档", 18);
        title.FontWeight = FontWeight.SemiBold;
        var top = Ui.Column(title, _aiCaption, AiActions(_aiConnect,
            AiButton("模型与 API", () => _ = OpenApiSettings()), AiButton("清空", () => _ = RunAi(ClearAiChat))),
            _aiPicker, _aiSettings, _aiRecall,
            AiActions(AiButton("查看上下文", () => _ = RunAi(PreviewAi)),
                AiButton("提取设定", () => _ = ExtractFacts()),
                AiButton("选区存记忆", () => _ = RememberSelection())));
        top.Spacing = 4;
        Button Chip(string text, string prompt) => AiButton(text, () =>
        {
            _aiPrompt.Text = prompt;
            _aiPrompt.Focus();
            _aiPrompt.CaretIndex = prompt.Length;
        });
        var chips = AiActions(
            Chip("续写情节", "请根据当前章节和已提供的设定，续写一段自然衔接的情节。保持人物性格和叙述视角一致，只返回可以接在原文后面的正文。"),
            Chip("检查矛盾", "请检查当前条目与已提供设定之间的矛盾，给出原文依据和修改建议。把确定冲突与可能需要我确认的问题分开。"),
            Chip("人物动机", "请分析当前人物或章节中人物的欲望、恐惧、行为动机和关系冲突，给出三个可供选择的深化方向。未提供的设定请明确标注为创作建议。"));
        var buttons = AiActions(_aiStop, _aiSend);
        DockPanel.SetDock(buttons, Dock.Right);
        var bottom = Ui.Column(chips, _aiPrompt, new DockPanel { Children = { buttons, _aiStatus } });
        bottom.Spacing = 4;
        UpdateAiControls();
        var layout = AiLayout(top, _aiScroll, bottom);
        layout.Margin = new Thickness(12, 16, 14, 6);
        return layout;
    }

    private void UpdateAiControls()
    {
        if (_aiSend == null) return;
        _aiStop.IsVisible = AiBusy;
        _aiConnect.IsEnabled = !AiBusy;
        _aiConnect.Content = _aiApi != null ? "切换服务" : _aiCodex?.IsConnected == true ? "重新连接" : "连接 Codex";
        _aiPicker.IsEnabled = !AiBusy && _aiModels.Count > 0;
        _aiSend.IsEnabled = !AiBusy && AiModel != null && (_aiApi != null || _aiCodex?.IsConnected == true);
    }

    private void StopAssistant()
    {
        if (_aiPending == null) return;
        _aiStatus.Text = "正在停止…";
        _aiPending.Cancel();
    }

    private async Task RunAi(Func<CancellationToken, Task> work)
    {
        if (!InBook) return;
        if (AiBusy) { Status("请等待当前 AI 任务完成或点击停止。"); return; }
        var owner = _store;
        using var token = new CancellationTokenSource();
        _aiPending = token;
        UpdateAiControls();
        try { await work(token.Token); }
        catch (OperationCanceledException) { if (_aiOwner == owner) _aiStatus.Text = "已停止"; }
        catch (Exception ex)
        {
            if (_aiOwner == owner)
            {
                _aiStatus.Text = "未完成";
                ShowAiNotice(ex.Message);
                await Ui.Message(this, ex.Message);
            }
        }
        finally
        {
            if (_aiPending == token)
            {
                if (_aiCodex is { IsConnected: false } ended)
                {
                    _aiCodex = null;
                    SetAiModels([], null);
                    _aiStatus.Text = "已断开，请重新连接";
                    await ended.DisposeAsync();
                }
                _aiPending = null;
                UpdateAiControls();
            }
        }
    }

    private void ShowAiNotice(string message)
    {
        var text = AiLabel(message);
        text.Opacity = 0.83;
        AddAiControl(text);
    }

    private void AddAiControl(Control item)
    {
        while (_aiCards.Children.Count >= AiHistory.DisplayLimit) _aiCards.Children.RemoveAt(0);
        _aiCards.Children.Add(item);
        Dispatcher.UIThread.Post(() => _aiScroll.ScrollToEnd(), DispatcherPriority.Background);
    }

    private (TextBox Text, WrapPanel Actions) AddAiCard(ChatRecord row)
    {
        var by = AiLabel(row.Role == "user" ? "作者" : row.ServiceName ?? "Codex");
        by.FontWeight = FontWeight.SemiBold;
        var text = AiReadOnly(row.Text);
        text.MaxHeight = 440;
        text.Padding = new Thickness(4);
        text.BorderThickness = new Thickness(0);
        text.Background = Brushes.Transparent;
        var actions = new WrapPanel();
        var card = Ui.Column(by, text, actions);
        card.Spacing = 2;
        AddAiControl(card);
        AddAiActions(row, actions);
        return (text, actions);
    }

    private void AddAiActions(ChatRecord row, WrapPanel actions)
    {
        if (row.Role == "user" && row.Complete) return;
        var owner = _aiOwner;
        void Action(string label, Func<Task> work)
        {
            actions.Children.Add(AiButton(label, () =>
            {
                if (_aiOwner == owner && _aiHistory.Rows.Contains(row))
                    _ = RunAi(_ => work());
            }));
        }

        if (row.Role == "user")
        {
            Action("重新编辑", () =>
            {
                _aiPrompt.Text = row.Text;
                _aiPrompt.Focus();
                return Task.CompletedTask;
            });
            return;
        }
        Action("复制", async () =>
        {
            if (Clipboard == null) throw new IOException("剪贴板不可用。");
            await Clipboard.SetTextAsync(row.Text);
            _aiStatus.Text = "已复制";
        });
        if (!row.Complete)
        {
            Action("重试", async () =>
            {
                var previous = _aiHistory.Rows.TakeWhile(r => r != row).LastOrDefault();
                if (previous is not { Role: "user" } || previous.ServiceId != row.ServiceId)
                {
                    await Ui.Message(this, "原请求已不在记录中，请重新输入。");
                    return;
                }
                _aiPrompt.Text = previous.Text;
                _aiPrompt.Focus();
                _aiStatus.Text = "请核对当前条目与服务后发送";
            });
            return;
        }
        if (row.EntryId != null) Action("追加原条目", () => AppendAiAnswer(row));
        Action("存为笔记", () => SaveAiNote(row.Text, false, $"来自 {row.ServiceName ?? "Codex"} 的创作建议"));
        Action("存为记忆", () => SaveAiNote(row.Text, true, $"来自 {row.ServiceName ?? "Codex"} 回答"));
    }
}
