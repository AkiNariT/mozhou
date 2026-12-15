using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Mozhou.Codex;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private static Window AiDialog(string title, double width, double height) =>
        new()
        {
            Title = title, Width = width, Height = height, MinWidth = 410, MinHeight = 350,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

    private void SetAiModels(IReadOnlyList<CodexModel> models, string? preferred)
    {
        _aiModels = models;
        _aiPicker.ItemsSource = models.Select(m => m.DisplayName).ToArray();
        var select = models.FirstOrDefault(m => m.Id == preferred) ?? models.FirstOrDefault(m => m.IsDefault);
        _aiPicker.SelectedIndex = models.Count == 0 ? -1 : select == null ? 0 : models.ToList().IndexOf(select);
        UpdateAiControls();
    }

    private void SaveCodexChoice(string? path, string model)
    {
        var changed = _aiPreferences with { CodexPath = path, Model = model };
        if (changed == _aiPreferences) return;
        _aiPreferences = changed;
        try { changed.Write(DataRoot); }
        catch (Exception e) { ShowAiNotice("本次选择仅在当前窗口生效。" + e.Message); }
    }

    private async Task DisconnectAi()
    {
        var old = _aiCodex;
        _aiCodex = null;
        _aiApi = null;
        _aiCaption.Text = "Codex · 共用现有账号额度";
        _aiStatus.Text = "尚未连接";
        SetAiModels([], null);
        if (old != null) await old.DisposeAsync();
    }

    private async Task ConnectCodex(CancellationToken token)
    {
        await DisconnectAi();
        token.ThrowIfCancellationRequested();
        var path = _aiPreferences.CodexPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) path = CodexClient.FindExecutable();
        if (path == null)
            throw new FileNotFoundException("未找到 Codex。请先安装并登录官方客户端，或在「模型与 API」中选择 Codex 可执行文件。");
        _aiStatus.Text = "正在连接…";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var client = new CodexClient(path, Path.Combine(DataRoot, ".codex-workspace"));
        try
        {
            var status = await client.ConnectAsync(deadline.Token);
            token.ThrowIfCancellationRequested();
            if (!status.IsChatGpt) throw new InvalidOperationException(status.Message);
            if (client.Models.Count == 0) throw new InvalidOperationException("此账号没有可选模型。");
            _aiCodex = client;
            _aiStatus.Text = status.Message;
            SetAiModels(client.Models, _aiPreferences.Model);
            if (AiModel != null) SaveCodexChoice(path, AiModel.Id);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await client.DisposeAsync();
            throw new TimeoutException("连接 Codex 超时，请重试。");
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    private Task OpenApiSettings() => RunAi(EditApiSettings);

    private async Task EditApiSettings(CancellationToken token)
    {
        var dialog = AiDialog("模型与 API 设置", 595, 675);
        var profiles = _aiPreferences.ApiProfiles.ToList();
        var codexPath = _aiPreferences.CodexPath;
        ApiSession? selected = null;
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "新配置" };
        var name = new TextBox { Watermark = "服务名称" };
        var address = new TextBox { Watermark = "https://example.com/v1" };
        var models = new TextBox { Watermark = "用逗号或换行分隔，第一个为默认模型", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 66, MaxHeight = 92 };
        var key = new TextBox { Watermark = "无需认证时可留空", PasswordChar = '●', IsUndoEnabled = false };
        var streaming = new CheckBox { Content = "流式输出", IsChecked = true };
        var status = AiLabel("");
        var pathLabel = AiLabel(codexPath ?? "自动查找 Codex");
        Button remove = null!;
        remove = AiButton("删除", async () =>
        {
            if (picker.SelectedItem is not ApiProfile profile ||
                !await Ui.Confirm(dialog, $"删除「{profile.Name}」？已有对话将保留。")) return;
            profiles.Remove(profile);
            Display(profiles.FirstOrDefault());
            status.Text = "点击「使用 Codex」或「保存并使用 API」保存变更。";
        });
        void ShowProfile(ApiProfile? profile)
        {
            key.Text = "";
            name.Text = profile?.Name ?? "";
            address.Text = profile?.Address ?? "";
            models.Text = string.Join("\n", profile?.Models ?? []);
            streaming.IsChecked = profile?.Stream ?? true;
            remove.IsEnabled = profile != null;
            status.Text = "";
        }
        void Display(ApiProfile? profile)
        {
            picker.ItemsSource = profiles.ToArray();
            picker.SelectedItem = profile;
            ShowProfile(profile);
        }
        picker.SelectionChanged += (_, _) => ShowProfile(picker.SelectedItem as ApiProfile);
        address.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) key.Text = ""; };
        dialog.Closed += (_, _) => key.Text = "";
        Display(profiles.FirstOrDefault(p => p.Id == _aiApi?.Profile.Id) ?? profiles.FirstOrDefault());
        var create = AiButton("新增", () => { Display(null); name.Focus(); });
        var select = AiButton("选择 Codex 文件…", async () =>
        {
            try
            {
                var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    { Title = "选择可信的官方 Codex 可执行文件", AllowMultiple = false });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                if (Directory.Exists(path) && path.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                    path = Path.Combine(path, "Contents", "Resources", "codex");
                if (!File.Exists(path)) { status.Text = "找不到 Codex 可执行文件。"; return; }
                codexPath = path;
                pathLabel.Text = path;
            }
            catch (Exception error) { status.Text = error.Message; }
        });
        var apply = Ui.Primary(AiButton("保存并使用 API", () =>
        {
            try
            {
                var previous = picker.SelectedItem as ApiProfile;
                selected = ApiSession.Create(profiles, previous, name.Text ?? "", address.Text ?? "",
                    models.Text ?? "", streaming.IsChecked == true, key.Text ?? "");
                if (previous == null) profiles.Add(selected.Profile);
                else profiles[profiles.IndexOf(previous)] = selected.Profile;
                dialog.Close(true);
            }
            catch (Exception error) { status.Text = error.Message; }
        }));
        var actions = AiActions(AiButton("取消", () => dialog.Close(false)), AiButton("使用 Codex", () => dialog.Close(true)), apply);
        var content = Ui.Column(Ui.Label("官方 Codex", 16, true), pathLabel, AiActions(select,
            AiButton("自动查找", () => { codexPath = null; pathLabel.Text = "自动查找 Codex"; })),
            Ui.Label("自定义服务 · Chat Completions", 16, true),
            picker, AiActions(create, remove), name, AiLabel("服务基址 · 远程使用 HTTPS，本机回环地址可使用 HTTP"),
            address, AiLabel("模型 ID"), models,
            AiLabel("临时密钥 · 仅在本次启用期间使用，切换服务或离开书稿后清除。请勿写入网址、名称或模型。"), key, streaming);
        var bottom = Ui.Column(status, actions);
        bottom.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dialog.Content = new DockPanel
        {
            Margin = new Thickness(22),
            Children = { bottom, new ScrollViewer { Content = content } }
        };
        if (!await dialog.ShowDialog<bool>(this)) return;
        token.ThrowIfCancellationRequested();
        var updated = _aiPreferences with { ApiProfiles = profiles, CodexPath = codexPath };
        updated.Write(DataRoot);
        _aiPreferences = updated;
        await DisconnectAi();
        token.ThrowIfCancellationRequested();
        if (selected == null) { await ConnectCodex(token); return; }
        _aiApi = selected;
        _aiCaption.Text = "自定义 API · " + selected.Profile.Name;
        _aiStatus.Text = "发送前核对";
        SetAiModels(selected.Profile.Models.Select((id, i) => new CodexModel(id, id, i == 0)).ToArray(), null);
    }
}
