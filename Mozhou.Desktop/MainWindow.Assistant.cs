using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Mozhou.Codex;
using Mozhou.Core;
namespace Mozhou.Desktop;
public sealed class ChatRecord
{
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
    public string? EntryId { get; set; }
    public string? ServiceId { get; set; }
    public string? ServiceName { get; set; }
    public bool Complete { get; set; } = true;
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}
public partial class MainWindow
{
    private CodexClient? _codex;
    private CancellationTokenSource? _generationCancellation;
    private bool _generating, _connecting;
    private const int ChatHistoryLimit = 100;
    private const int ChatCardLimit = 40;
    private readonly List<ChatRecord> _chat = [];
    private bool _chatDamaged, _chatSaveFailed;

    private async void ConnectClick(object sender, RoutedEventArgs e)
    {
        if (_generating || _connecting) return;
        if (_api != null) { ApiSettingsClick(sender, e); return; }
        _connecting = true; ConnectButton.IsEnabled = false; SendButton.IsEnabled = false;
        ConnectionStatus.Text = "● 正在连接…"; AiStatus.Text = "正在读取账号";
        try
        {
            string? path = _settings.CodexPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) path = CodexClient.FindExecutable();
            if (path == null) throw new FileNotFoundException("未找到 Codex。请先安装官方 Codex，或在齿轮设置中选择 codex.exe。");
            await DisconnectCodexAsync();
            _codex = new CodexClient(path, Path.Combine(SettingsStore.DataRoot, ".codex-workspace"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var status = await _codex.ConnectAsync(timeout.Token);
            if (!status.IsChatGpt) throw new InvalidOperationException(status.Message);
            ConnectionStatus.Text = "● ChatGPT 已连接"; ConnectionStatus.ToolTip = status.Message;
            ConnectionStatus.Foreground = (Brush)FindResource("Accent");
            ModelPicker.ItemsSource = _codex.Models;
            ModelPicker.SelectedItem = _codex.Models.FirstOrDefault(m => m.Id == _settings.Model) ?? _codex.Models.FirstOrDefault(m => m.IsDefault) ?? _codex.Models.FirstOrDefault();
            ModelPicker.IsEnabled = true; SendButton.IsEnabled = ModelPicker.SelectedItem != null;
            ConnectButton.Content = "重新连接"; AiStatus.Text = "已就绪";
            _settings.CodexPath = path; SavePreferences();
        }
        catch (Exception ex)
        {
            await DisconnectCodexAsync();
            ConnectionStatus.Text = "● 连接未完成"; ConnectionStatus.ToolTip = ex.Message; AiStatus.Text = "请检查连接";
            AddNotice("连接失败：" + (ex is OperationCanceledException ? "连接超时，请重试。" : ex.Message));
        }
        finally { _connecting = false; ConnectButton.IsEnabled = true; }
    }

    private async Task DisconnectCodexAsync()
    {
        var client = _codex;
        _codex = null;
        ModelPicker.ItemsSource = null; ModelPicker.IsEnabled = false; SendButton.IsEnabled = false;
        if (client != null) await client.DisposeAsync();
    }

    private void CodexSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_generating || _connecting) return;
        var file = new OpenFileDialog { Title = "选择官方 Codex 可执行文件 codex.exe", Filter = "Codex 可执行文件|codex.exe|可执行文件|*.exe", FileName = _settings.CodexPath ?? CodexClient.FindExecutable() ?? "" };
        if (file.ShowDialog(this) == true) { _settings.CodexPath = file.FileName; SavePreferences(); ConnectClick(sender, e); }
    }
    private void PromptChipClick(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string prompt }) { PromptBox.Text = prompt; PromptBox.Focus(); } }
    private void PromptKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; SendClick(sender, e); } }
    private string BuildRequest(string instruction)
    {
        // In older chats the author row was marked complete before the reply arrived.
        // Keep standalone successful replies (history rollover), but never replay an unpaired request.
        // Legacy rows have a null service id and belong exclusively to Codex.
        var scope = _api?.ServiceId;
        var history = _chat.Where((row, index) => row.ServiceId == scope && row.Complete && (row.Role == "assistant" ||
                index + 1 < _chat.Count && _chat[index + 1] is { Role: "assistant", Complete: true } next && next.ServiceId == scope))
            .Select(row => (row.Role == "user", row.Text));
        return ProjectContent.BuildPrompt(_project, _selected, instruction, IncludeSettings.IsChecked == true,
            history, IncludeRecall.IsChecked == true);
    }
    private void ContextClick(object sender, RoutedEventArgs e)
    {
        if (_store == null) return;
        Dialogs.Text(this, $"本次将发送给 {_api?.Profile.Name ?? "Codex"} 的上下文", BuildRequest(string.IsNullOrWhiteSpace(PromptBox.Text) ? "请根据当前资料协助创作。" : PromptBox.Text.Trim()));
    }
    private async void SendClick(object sender, RoutedEventArgs e)
    {
        var api = _api;
        if (_generating || _connecting || (_codex == null && api == null) || _store == null || !SendButton.IsEnabled ||
            ModelPicker.SelectedItem is not CodexModel model) return;
        string instruction = PromptBox.Text.Trim(); if (instruction.Length == 0) { PromptBox.Focus(); return; }
        if (!Flush()) { AddNotice("当前内容尚未保存，请先处理底部提示，再发送请求。"); return; }
        string prompt = BuildRequest(instruction); string? targetId = _selected?.Id;
        string projectId = _project.Id;
        if (api != null && !ConfirmApiRequest(api, model.Id, prompt)) return;
        var user = new ChatRecord { Role = "user", Text = instruction, EntryId = targetId, Complete = false,
            ServiceId = api?.ServiceId, ServiceName = api?.Profile.Name };
        _chat.Add(user); AddChatCard(user); PersistChat();
        var answer = new ChatRecord { Role = "assistant", Text = "", EntryId = targetId, Complete = false,
            ServiceId = api?.ServiceId, ServiceName = api?.Profile.Name };
        var (answerBox, actions) = AddChatCard(answer);
        answerBox.Text = "正在组织思路…"; answerBox.Foreground = (Brush)FindResource("Muted");
        _generating = true; _generationCancellation = new CancellationTokenSource();
        SendButton.IsEnabled = false; ConnectButton.IsEnabled = false; ModelPicker.IsEnabled = false; CancelButton.Visibility = Visibility.Visible;
        AiStatus.Text = "生成中"; PromptBox.Clear();
        if (api == null) { _settings.Model = model.Id; SavePreferences(); }
        var hasStreamedText = false;
        using var streamed = new BufferedTextStream(batch =>
        {
            if (!hasStreamedText)
            {
                answerBox.Clear(); answerBox.Foreground = (Brush)FindResource("Ink"); hasStreamedText = true;
            }
            answerBox.AppendText(batch);
            ChatScroll.ScrollToEnd();
        });
        var streamTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        EventHandler flushStream = (_, _) => streamed.Flush();
        streamTimer.Tick += flushStream;
        string CompleteStream()
        {
            streamTimer.Stop();
            streamTimer.Tick -= flushStream;
            return streamed.Complete();
        }
        try
        {
            streamTimer.Start();
            var result = api == null
                ? await _codex!.GenerateAsync(prompt, model.Id, streamed.Append, _generationCancellation.Token)
                : await api.Client.GenerateAsync(prompt, model.Id, streamed.Append, _generationCancellation.Token);
            CompleteStream();
            answer.Text = result; user.Complete = answer.Complete = true; answerBox.Text = result; answerBox.Foreground = (Brush)FindResource("Ink");
            AddAdoptionButtons(actions, answer, projectId); AiStatus.Text = "生成完成";
        }
        catch (OperationCanceledException)
        {
            var partial = CompleteStream();
            answer.Text = partial.Length == 0 ? "本次生成已停止。" : partial + "\n\n（生成已停止，以上内容不完整。）";
            answerBox.Text = answer.Text; AiStatus.Text = "已停止";
        }
        catch (Exception ex)
        {
            var partial = CompleteStream();
            answer.Text = "本次生成未完成：" + ex.Message + (partial.Length > 0 ? "\n\n已收到的部分内容：\n" + partial : "");
            answerBox.Text = answer.Text; answerBox.Foreground = (Brush)FindResource("ErrorInk"); AiStatus.Text = "生成未完成";
        }
        finally
        {
            streamTimer.Stop(); streamTimer.Tick -= flushStream; streamed.Dispose();
            _chat.Add(answer); PersistChat();
            CancelButton.Visibility = Visibility.Collapsed;
            if (api != null || _codex?.IsConnected == true)
            {
                ModelPicker.IsEnabled = true;
                SendButton.IsEnabled = ModelPicker.SelectedItem != null;
            }
            else
            {
                ConnectionStatus.Text = "● 已断开，请重新连接"; ConnectionStatus.ToolTip = null;
                ConnectionStatus.Foreground = (Brush)FindResource("Muted");
                await DisconnectCodexAsync();
            }
            _generating = false; _generationCancellation.Dispose(); _generationCancellation = null;
            ConnectButton.IsEnabled = true; ChatScroll.ScrollToEnd();
            if (_closeRequested) { _closeRequested = false; Close(); }
        }
    }
    private void CancelClick(object sender, RoutedEventArgs e) { _generationCancellation?.Cancel(); AiStatus.Text = "正在停止…"; }

    private (TextBox Text, WrapPanel Actions) AddChatCard(ChatRecord record)
    {
        bool user = record.Role == "user";
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = user ? "作者" : record.ServiceName ?? "CODEX", FontSize = 11, FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 8)
        });
        var text = new TextBox
        {
            Text = record.Text, IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Foreground = (Brush)FindResource("Ink"), Padding = new Thickness(0),
            FontSize = 13, VerticalContentAlignment = VerticalAlignment.Top
        };
        content.Children.Add(text);
        var actions = new WrapPanel(); content.Children.Add(actions);
        var card = new Border
        {
            Background = user ? (Brush)FindResource("Surface") : Brushes.Transparent,
            BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(user ? 2 : 0),
            Padding = user ? new Thickness(12, 11, 12, 11) : new Thickness(0, 6, 0, 6),
            Margin = new Thickness(0, 6, 0, user ? 14 : 20), Child = content
        };
        AppendChatCard(card);
        return (text, actions);
    }
    private void AppendChatCard(Border card)
    {
        // Child zero is the permanent introduction. Notices and replies share the same display budget.
        var children = ChatMessages.Children;
        while (children.Count > ChatCardLimit) children.RemoveAt(1);
        children.Add(card);
        ChatScroll.ScrollToEnd();
    }
    private void AddAdoptionButtons(WrapPanel actions, ChatRecord answer, string projectId)
    {
        var service = answer.ServiceName ?? "Codex";
        actions.Margin = new Thickness(0, 10, 0, 0);
        Button Make(string label, RoutedEventHandler handler)
        {
            var b = new Button
            {
                Content = label, Style = (Style)FindResource("Ghost"), FontSize = 11,
                Padding = new Thickness(7, 3, 7, 3), MinHeight = 26, Margin = new Thickness(0, 0, 5, 0)
            };
            b.Click += (sender, e) =>
            {
                // A copied manuscript can have the same project and entry IDs, but never the same live reply.
                if (_project.Id == projectId && _chat.Contains(answer)) handler(sender, e);
            };
            actions.Children.Add(b);
            return b;
        }
        Make("复制", (_, _) => { try { Clipboard.SetText(answer.Text); AiStatus.Text = "已复制"; } catch (Exception ex) { AddNotice("复制失败：" + ex.Message); } });
        if (answer.EntryId != null)
            Make("追加原条目", (_, _) =>
            {
                if (!Flush()) return;
                var target = _project.Entries.FirstOrDefault(x => x.Id == answer.EntryId && x.Kind != ChapterDesk.Bin);
                if (target == null) { AddNotice("原条目已删除，请将回答另存为笔记。"); return; }
                if (MessageBox.Show(this, $"把这段回答追加到「{target.Title}」末尾？", $"采用 {service} 内容", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                target.Content = target.Content.TrimEnd() + "\n\n" + answer.Text; target.UpdatedAt = DateTimeOffset.Now;
                MarkDirty(); Flush(); if (_selected?.Id == target.Id) SelectEntry(target);
            });
        Make("存为笔记", (_, _) =>
        {
            if (!Flush()) return;
            var title = Dialogs.Input(this, "保存为灵感笔记", "笔记标题", service + " 灵感 " + DateTime.Now.ToString("MM-dd HH:mm")); if (title == null) return;
            var entry = ProjectContent.CreateEntry("note"); entry.Title = title; entry.Content = answer.Text; entry.Summary = $"来自 {service} 的创作建议"; _project.Entries.Add(entry);
            MarkDirty(); Flush(); _section = "note"; RefreshNavigation(); RefreshList(entry.Id);
        });
        Make("存为记忆", (_, _) =>
        {
            RememberText(answer.Text, $"来自 {service} 回答");
        });
    }
    private void AddNotice(string message)
    {
        AppendChatCard(new Border
        {
            Background = (Brush)FindResource("Surface"), BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 8, 0, 16),
            Child = new TextBlock
            {
                Text = message, FontSize = 12, LineHeight = 20, TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("NoticeInk")
            }
        });
    }
    private void ClearChatForProject()
    {
        IncludeRecall.IsChecked = false;
        _chat.Clear(); _chatDamaged = false; _chatSaveFailed = false;
        while (ChatMessages.Children.Count > 1) ChatMessages.Children.RemoveAt(1);
        if (_store == null) return;
        try
        {
            var bytes = _store.ReadChat();
            if (bytes == null) return;
            var history = JsonSerializer.Deserialize<List<ChatRecord>>(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            if (history == null || history.Any(x => x == null || x.Text == null || x.Role is not ("user" or "assistant")))
                throw new InvalidDataException("对话记录结构无效。");
            _chat.AddRange(history.TakeLast(ChatHistoryLimit));
            foreach (var message in _chat.TakeLast(ChatCardLimit)) { var (_, actions) = AddChatCard(message); if (message.Role == "assistant" && message.Complete) AddAdoptionButtons(actions, message, _project.Id); }
        }
        catch { _chat.Clear(); _chatDamaged = true; AddNotice("对话记录无法读取，原文件已保留。本次新对话可继续使用，但不会覆盖旧记录。"); }
    }
    private void PersistChat()
    {
        if (_chat.Count > ChatHistoryLimit) _chat.RemoveRange(0, _chat.Count - ChatHistoryLimit);
        if (_store == null || _chatDamaged) return;
        FinishAutoSave(); // Keep manuscript and chat transactions on this store serialized.
        try
        {
            _store.SaveChat(JsonSerializer.SerializeToUtf8Bytes(_chat, new JsonSerializerOptions { WriteIndented = true }));
            if (_chatSaveFailed && !_dirty) SetSaveStatus("● 已保存到本地", false);
            _chatSaveFailed = false;
        }
        catch (Exception ex)
        {
            _chatSaveFailed = true;
            SetSaveStatus(_dirty ? "正文和对话尚未保存，请先保留草稿。" : "对话尚未保存，请在「项目」中另存为墨舟文档，保留当前聊天。", true);
            SaveStatus.ToolTip = ex.Message;
            AddNotice("对话记录保存失败：" + ex.Message);
        }
    }
}
