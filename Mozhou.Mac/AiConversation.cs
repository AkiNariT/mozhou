using Avalonia.Controls;
using Avalonia.Threading;
using Mozhou.Codex;
using Mozhou.Core;
using Mozhou.Desktop;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private void LoadAssistant()
    {
        if (!InBook || ReferenceEquals(_aiOwner, _store)) return;
        ResetAssistant();
        _aiOwner = _store;
        try { _aiPreferences = AiPreferences.Read(DataRoot); }
        catch (Exception ex) { ShowAiNotice("读取本机模型配置失败。" + ex.Message); }
        try
        {
            _aiHistory.Load(_store.ReadChat());
            if (_aiHistory.Rows.Count == 0)
                ShowAiNotice("可连接 Codex 或设置自定义 API。发送前可查看上下文，回答仅在你选择采用时才会加入书稿。");
            foreach (var row in _aiHistory.Rows.TakeLast(AiHistory.DisplayLimit)) AddAiCard(row);
        }
        catch
        {
            _aiDamaged = true;
            ShowAiNotice("无法读取对话，已保留旧记录。本次对话仅在当前窗口有效，关闭前请复制要保留的内容。");
        }
    }

    private void ResetAssistant()
    {
        _aiOwner = null;
        _aiPending?.Cancel();
        _aiPending = null;
        if (_aiCodex != null) _ = _aiCodex.DisposeAsync();
        _aiCodex = null;
        _aiApi = null;
        _aiHistory.Load(null);
        _aiDirty = _aiDamaged = false;
        _aiCards.Children.Clear();
        _aiPrompt.IsUndoEnabled = false;
        _aiPrompt.Text = "";
        _aiPrompt.ClearSelection();
        _aiPrompt.IsUndoEnabled = true;
        _aiRecall.IsChecked = false;
        _aiCaption.Text = "Codex · 共用现有账号额度";
        _aiStatus.Text = "尚未连接";
        SetAiModels([], null);
        UpdateAiControls();
    }

    private byte[]? ChatOverride() =>
        InBook && _aiOwner == _store && !_aiDamaged && _aiDirty ? _aiHistory.Serialize() : null;

    private async Task<bool> FlushChat()
    {
        if (!_aiDirty || _aiDamaged || !InBook || _aiOwner != _store) return true;
        var owner = _aiOwner;
        try
        {
            await WaitForWriter();
            if (_aiOwner != owner || !InBook || _store != owner) return false;
            if (_aiDirty)
            {
                owner.SaveChat(_aiHistory.Serialize());
                _aiDirty = false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Status("对话未保存，请另存为新文档保留当前聊天。" + ex.Message);
            ShowAiNotice("对话保存失败。" + ex.Message);
            return false;
        }
    }

    private async Task ClearAiChat(CancellationToken token)
    {
        if (_aiDamaged) { await Ui.Message(this, "现有聊天记录无法读取，为保留原件不能清空。"); return; }
        if (_aiHistory.Rows.Count == 0 || !await Ui.Confirm(this, "清空本书全部 AI 对话？书稿历史不包含聊天记录，清空后无法通过历史恢复。")) return;
        if (!await FlushAsync()) return;
        token.ThrowIfCancellationRequested();
        // Commit first so a conflict cannot discard the current chat in memory.
        _store.SaveChat("[]"u8.ToArray());
        _aiHistory.Load(null);
        _aiCards.Children.Clear();
        _aiStatus.Text = "已清空";
    }

    private string AiPrompt(string instruction) => _aiHistory.Prompt(_project, _entry, instruction,
        _aiSettings.IsChecked == true, _aiRecall.IsChecked == true, _aiApi?.ServiceId);

    private async Task PreviewAi(CancellationToken token)
    {
        var text = _aiPrompt.Text?.Trim();
        await ConfirmAiContent(AiPrompt(string.IsNullOrWhiteSpace(text) ? "请根据当前资料协助创作。" : text), AiModel, null);
    }

    private async Task<bool> ConfirmAiContent(string prompt, CodexModel? model, string? action, string? scope = null)
    {
        var dialog = AiDialog(action == null ? "查看上下文" : "发送前核对", 690, 620);
        var sender = _aiApi == null ? "Codex · 使用当前账号额度" :
            $"{_aiApi.Profile.Name}\n{_aiApi.Client.Endpoint.AbsoluteUri}\n请核对服务来源。仅向这里发送下方内容和本次启用的密钥，服务可能收费。";
        var info = AiLabel($"{sender}\n模型   {model?.Id ?? "尚未选择"}\n{scope ?? "请核对书稿范围与对话记录。"}", 14);
        var buttons = AiActions(AiButton(action == null ? "关闭" : "取消", () => dialog.Close(false)));
        if (action != null) buttons.Children.Add(AiButton(action, () => dialog.Close(true)));
        var preview = AiReadOnly(prompt);
        preview.Margin = new Avalonia.Thickness(0, 14);
        var layout = AiLayout(info, preview, buttons);
        layout.Margin = new Avalonia.Thickness(22);
        dialog.Content = layout;
        return await dialog.ShowDialog<bool>(this);
    }

    private Task<string> GenerateAi(string prompt, string model, Action<string>? delta, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_aiApi != null) return _aiApi.Client.GenerateAsync(prompt, model, delta, token);
        if (_aiCodex?.IsConnected == true) return _aiCodex.GenerateAsync(prompt, model, delta, token);
        throw new InvalidOperationException("请先连接 Codex 或启用自定义 API。");
    }

    private async Task SendAi(CancellationToken token)
    {
        if (AiModel is not { } model || (_aiApi == null && _aiCodex?.IsConnected != true))
            throw new InvalidOperationException("请先连接 Codex 或启用自定义 API 并选择模型。");
        var instruction = _aiPrompt.Text?.Trim();
        if (string.IsNullOrEmpty(instruction)) { _aiPrompt.Focus(); return; }
        if (!await FlushAsync()) return;
        var prompt = AiPrompt(instruction);
        var target = _entry?.Id;
        if (_aiApi != null && !await ConfirmAiContent(prompt, model, "确认发送")) return;
        token.ThrowIfCancellationRequested();
        if (_aiApi == null) SaveCodexChoice(_aiPreferences.CodexPath, model.Id);
        var owner = _aiOwner;
        ChatRecord Row(string role, string text) => new()
        {
            Role = role, Text = text, EntryId = target, Complete = false,
            ServiceId = _aiApi?.ServiceId, ServiceName = _aiApi?.Profile.Name
        };
        var user = Row("user", instruction);
        var answer = Row("assistant", "");
        _aiHistory.Add(user);
        var author = AddAiCard(user);
        author.Actions.Children.Clear();
        _aiDirty = !_aiDamaged;
        await FlushChat();
        if (_aiOwner != owner) return;
        var card = AddAiCard(answer);
        card.Actions.Children.Clear();
        card.Text.Text = "正在组织思路…";
        _aiStatus.Text = "生成中";
        _aiPrompt.Text = "";
        var buffer = new System.Text.StringBuilder();
        using var stream = new BufferedTextStream(batch =>
        {
            buffer.Append(batch);
            card.Text.Text = buffer.ToString();
            card.Text.CaretIndex = buffer.Length;
            _aiScroll.ScrollToEnd();
        });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        EventHandler tick = (_, _) => stream.Flush();
        timer.Tick += tick;
        string status;
        try
        {
            timer.Start();
            answer.Text = await GenerateAi(prompt, model.Id, stream.Append, token);
            token.ThrowIfCancellationRequested();
            stream.Complete();
            user.Complete = answer.Complete = true;
            status = "已完成";
        }
        catch (OperationCanceledException)
        {
            var partial = stream.Complete();
            answer.Text = partial.Length == 0 ? "本次生成已停止。" : partial + "\n\n（生成已停止，以上内容不完整。）";
            status = "已停止";
        }
        catch (Exception error)
        {
            var partial = stream.Complete();
            answer.Text = "本次生成未完成。" + error.Message + (partial.Length == 0 ? "" : "\n\n已收到的部分内容：\n" + partial);
            status = "未完成";
        }
        finally
        {
            timer.Stop();
            timer.Tick -= tick;
        }
        if (_aiOwner != owner) return;
        card.Text.Text = answer.Text;
        _aiStatus.Text = _aiDamaged ? "本轮仅临时保留" : status;
        _aiHistory.Add(answer);
        AddAiActions(answer, card.Actions);
        _aiDirty = !_aiDamaged;
        await FlushChat();
        _aiScroll.ScrollToEnd();
    }
}
