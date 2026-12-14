using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Mozhou.Codex;

namespace Mozhou.Desktop;

public sealed partial class UserSettings
{
    public List<ApiProfile> ApiProfiles { get; set; } = [];
}

// Persist only the endpoint and the user's model list. Activation is always session-only.
public sealed record ApiProfile(string Id, string Name, string Address, string[] Models, bool Stream);

internal sealed class ApiSession(ApiProfile profile, ChatApiClient client)
{
    internal ApiProfile Profile { get; } = profile;
    internal ChatApiClient Client { get; } = client;
    internal string ServiceId { get; } = Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(profile.Id + "\n" + client.Endpoint.AbsoluteUri)));
    internal string Target(string model) => $"{Client.Endpoint.AbsoluteUri}\n模型  {model}";
}

public partial class MainWindow
{
    private ApiSession? _api;

    private async void ApiSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_generating || _connecting) { AiStatus.Text = "请先停止当前任务"; return; }
        var editor = new ApiSettingsWindow(_settings.ApiProfiles, _api?.Profile.Id) { Owner = this, Icon = Icon };
        if (editor.ShowDialog() != true) return;
        var previous = _settings.ApiProfiles;
        try
        {
            _settings.ApiProfiles = editor.SavedProfiles;
            SettingsStore.Write(_settings);
        }
        catch
        {
            _settings.ApiProfiles = previous;
            MessageBox.Show(this, "无法保存配置。请检查设置目录的写入权限。当前服务未变更。", "模型与 API");
            return;
        }
        if (editor.Session != null || _api != null)
        {
            _connecting = true;
            try
            {
                await DisconnectCodexAsync();
                SelectService(editor.Session);
            }
            finally { _connecting = false; }
        }
        if (editor.ChoosePath) CodexSettingsClick(sender, e);
    }

    internal void SelectService(ApiSession? session)
    {
        _api = session;
        var custom = session != null;
        ProviderCaption.Text = custom ? $"自定义 API · {session!.Profile.Name}" : "Codex · 共用现有账号额度";
        ConnectionStatus.Text = custom ? "● 发送前确认" : "● 尚未连接";
        ProviderCaption.ToolTip = ConnectionStatus.ToolTip = session?.Client.Endpoint.AbsoluteUri;
        ConnectionStatus.Foreground = (Brush)FindResource(custom ? "Accent" : "Muted");
        ConnectButton.Content = custom ? "切换服务" : "连接 Codex";
        AiStatus.Text = custom ? "已配置 API" : "请连接 Codex";
        ModelPicker.ItemsSource = session?.Profile.Models.Select((id, i) => new CodexModel(id, id, i == 0)).ToArray();
        ModelPicker.SelectedIndex = custom ? 0 : -1;
        ModelPicker.IsEnabled = SendButton.IsEnabled = custom;
    }

    private bool ConfirmApiRequest(ApiSession api, string model, string prompt)
    {
        var dialog = new Window
        {
            Title = "发送前核对 · 自定义 API", Owner = this, Icon = Icon, Width = 660, Height = 580,
            MinWidth = 440, MinHeight = 380, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new DockPanel { Margin = new Thickness(24) };
        dialog.Content = panel;
        var address = new TextBlock
        {
            Text = api.Target(model), TextWrapping = TextWrapping.Wrap, FontSize = 14,
            FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent")
        };
        DockPanel.SetDock(address, Dock.Top); panel.Children.Add(address);
        var notice = new TextBlock
        {
            Text = "仅向上述地址发送下方内容和本次配置的密钥。请核对服务来源、书稿范围与对话记录。服务可能另行收费。",
            TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 10, 0, 14)
        };
        DockPanel.SetDock(notice, Dock.Top); panel.Children.Add(notice);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 10, 0) });
        var send = new Button { Content = "确认发送", Style = (Style)FindResource("Primary") };
        send.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(send);
        panel.Children.Add(new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = prompt,
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        return dialog.ShowDialog() == true;
    }
}
