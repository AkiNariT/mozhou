using System.Windows;
using System.Windows.Controls;
using Mozhou.Codex;

namespace Mozhou.Desktop;

internal partial class ApiSettingsWindow : Window
{
    internal List<ApiProfile> SavedProfiles { get; }
    internal ApiSession? Session { get; private set; }
    internal bool ChoosePath { get; private set; }

    internal ApiSettingsWindow(List<ApiProfile>? profiles, string? current)
    {
        InitializeComponent();
        SavedProfiles = profiles?.Where(p => p?.Id != null && p.Name != null && p.Models != null).ToList() ?? [];
        Profiles.ItemsSource = SavedProfiles;
        Profiles.SelectedItem = SavedProfiles.FirstOrDefault(p => p.Id == current) ?? SavedProfiles.FirstOrDefault();
        if (Profiles.SelectedItem == null) Display(null);
        Closed += (_, _) => KeyBox.Clear();
    }

    private void AddressChanged(object sender, TextChangedEventArgs e) => KeyBox?.Clear();
    private void ProfileChanged(object sender, SelectionChangedEventArgs e) => Display(Profiles.SelectedItem as ApiProfile);

    private void Display(ApiProfile? profile)
    {
        KeyBox.Clear();
        NameBox.Text = profile?.Name ?? "";
        AddressBox.Text = profile?.Address ?? "";
        ModelsBox.Text = string.Join(Environment.NewLine, profile?.Models ?? []);
        Streaming.IsChecked = profile?.Stream ?? true;
        DeleteAction.IsEnabled = profile != null;
        Status.Text = "";
    }

    private void NewClick(object sender, RoutedEventArgs e)
    {
        Profiles.SelectedIndex = -1;
        Display(null);
        NameBox.Focus();
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (Profiles.SelectedItem is not ApiProfile selected) return;
        if (MessageBox.Show(this, $"删除配置「{selected.Name}」？不会删除对话记录。", "模型与 API",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        SavedProfiles.Remove(selected);
        Profiles.Items.Refresh();
        Profiles.SelectedItem = SavedProfiles.FirstOrDefault();
        if (Profiles.SelectedItem == null) Display(null);
        Status.Text = "已移出列表。点击「使用 Codex」或「保存并使用 API」保存变更。";
    }

    private void PathClick(object sender, RoutedEventArgs e) { ChoosePath = true; DialogResult = true; }
    private void CodexClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        try { Session = CreateSession(); }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException)
        {
            Status.Text = ex is UriFormatException ? "API 地址格式无效。" : ex.Message;
            return;
        }
        var index = Profiles.SelectedIndex;
        if (index < 0) SavedProfiles.Add(Session.Profile);
        else SavedProfiles[index] = Session.Profile;
        DialogResult = true;
    }

    internal ApiSession CreateSession()
    {
        var previous = Profiles.SelectedItem as ApiProfile;
        var name = NameBox.Text.Trim();
        var address = AddressBox.Text.Trim();
        var models = ModelsBox.Text.Split([',','，','\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (name.Length == 0 || SavedProfiles.Any(p => p.Id != previous?.Id && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("请输入未重复的配置名称。");
        if (models.Length == 0 || models.Any(id => id.Length > 160 || id.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))))
            throw new ArgumentException("请填写有效模型 ID，每个最多 160 个字符，不含空格。");
        var key = KeyBox.Password;
        if (key.Length > 0 && (address.Contains(key) || name.Contains(key) || models.Any(id => id.Contains(key))))
            throw new ArgumentException("请勿将密钥填写在地址、名称或模型中。");
        var profile = new ApiProfile(previous?.Id ?? Guid.NewGuid().ToString("N"), name, address, models, Streaming.IsChecked == true);
        return new ApiSession(profile, new ChatApiClient(address, key, profile.Stream));
    }
}
