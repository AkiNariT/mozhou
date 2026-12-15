using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private readonly DispatcherTimer _draftClock = new() { Interval = TimeSpan.FromSeconds(ManuscriptProtection.IntervalSeconds) };

    private async void PreserveDraft(object? sender, EventArgs args)
    {
        if (!_dirty || _store?.Protection is not { } protection) { _draftClock.Stop(); return; }
        await protection.CheckpointAsync(_project);
        if (_store?.Protection == protection && protection.Warning != null)
            SetSaveStatus(protection.Warning, true);
    }

    private void ProtectedSave(string caption)
    {
        _draftClock.Stop();
        _store?.Protection?.ClearDraft();
        if (_store?.Protection?.Warning is { } warning)
            SetSaveStatus("正文已保存。"+ warning, true);
        else SetSaveStatus(caption, false);
    }

    private void OfferRecovery(ProjectStore store)
    {
        _draftClock.Stop();
        try
        {
            var protection = store.EnableProtection(SettingsStore.DataRoot, _project);
            if (protection.HasDraft) SetSaveStatus("发现独立文字草稿。可在「本机草稿与备份」中另存查看。", true);
            else if (protection.Warning != null) SetSaveStatus(protection.Warning, true);
        }
        catch (Exception e) { SetSaveStatus("本机备份暂不可用。" + e.Message, true); }
    }

    private async void ShowProtectionClick(object sender, RoutedEventArgs args)
    {
        try
        {
            var current = _store?.Protection;
            var points = current?.Items() ?? ManuscriptProtection.All(SettingsStore.DataRoot);
            var win = new Window { Title="本机草稿与备份", Width=650, Height=456, Owner=this, Icon=Icon,
                MinWidth=460, MinHeight=300, WindowStartupLocation=WindowStartupLocation.CenterOwner };
            var list = new ListBox { ItemsSource=points, SelectedIndex=points.Length == 0 ? -1 : 0 };
            var caption = new TextBlock { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,12),
                Text=(current == null ? "本机所有作品" : "当前作品")+" · "+points.Length+" 份\n"+ManuscriptProtection.Description
                     +(current?.Warning is { } error ? "\n"+error : "") };
            var save = new Button { Content="另存为新书稿…", IsEnabled=points.Length>0, Padding=new Thickness(14,6,14,6) };
            save.Click += (_,_) => win.DialogResult=true;
            var cancel = new Button { Content="关闭", IsCancel=true, Padding=new Thickness(14,6,14,6), Margin=new Thickness(10,0,0,0) };
            var buttons = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right,
                Margin=new Thickness(0,12,0,0), Children={save,cancel} };
            DockPanel.SetDock(caption,Dock.Top); DockPanel.SetDock(buttons,Dock.Bottom);
            win.Content = new DockPanel { Margin=new Thickness(18), Children={caption,buttons,list} };
            if (win.ShowDialog()!=true || list.SelectedItem is not RecoveryPoint selected) return;
            var dialog = new SaveFileDialog { Title="选择新的书稿文件名", Filter="墨舟小说|*.mozhou",
                DefaultExt=".mozhou", FileName=selected.Title+"-恢复.mozhou", AddExtension=true, OverwritePrompt=false };
            if (dialog.ShowDialog(this)!=true) return;
            var path=dialog.FileName;
            await Task.Run(()=>selected.Recover(path));
            MessageBox.Show(this,"已另存书稿。可在书架打开查看，原稿和当前编辑保持不变。\n"+path,"恢复成功");
        }
        catch (Exception e) { ShowError("未能恢复本机备份",e); }
    }
}
