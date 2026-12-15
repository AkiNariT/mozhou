using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private readonly DispatcherTimer _draftClock = new() { Interval = TimeSpan.FromSeconds(ManuscriptProtection.IntervalSeconds) };

    private async void PreserveDraft(object? sender, EventArgs args)
    {
        if (!_dirty || !InBook || _store.Protection is not { } protection) { _draftClock.Stop(); return; }
        await protection.CheckpointAsync(_project);
        if (InBook && _store.Protection == protection && protection.Warning != null)
            Status(protection.Warning);
    }

    private void ProtectedSave()
    {
        _draftClock.Stop();
        _store.Protection?.ClearDraft();
        Status(_store.Protection?.Warning is { } warning ? "正文已保存。"+warning : $"已保存  ·  {DateTime.Now:HH:mm:ss}");
    }

    private void OfferRecovery(ProjectStore store)
    {
        try
        {
            var protection=store.EnableProtection(DataRoot,_project);
            if (protection.HasDraft) Status("发现独立文字草稿。可在「本机草稿与备份」中另存查看。");
            else if (protection.Warning != null) Status(protection.Warning);
        }
        catch (Exception e) { Status("本机备份暂不可用。" + e.Message); }
    }

    private async Task ShowProtection()
    {
        var current = InBook ? _store.Protection : null;
        var points = current?.Items() ?? ManuscriptProtection.All(DataRoot);
        var win = Dialog("本机草稿与备份",670,490);
        var list = new ListBox { ItemsSource=points, SelectedIndex=points.Length == 0 ? -1 : 0 };
        var save = Primary(Button("另存为新书稿…",()=>win.Close(true)));
        save.IsEnabled=points.Length>0;
        var buttons=Row(save,Button("关闭",()=>win.Close(false)));
        var caption = new TextBlock { TextWrapping=TextWrapping.Wrap,
            Text=(current==null?"本机所有作品":"当前作品")+" · "+points.Length+" 份\n"+ManuscriptProtection.Description
                 +(current?.Warning is { } error ? "\n"+error : "") };
        win.Content=Layout("Auto,12,*,12,Auto","*",(caption,0,0),(list,2,0),(buttons,4,0));
        if (!await win.ShowDialog<bool>(this) || list.SelectedItem is not RecoveryPoint selected) return;
        if (await Destination("选择新的书稿文件名",selected.Title+"-恢复","mozhou",true) is not {} path) return;
        await Task.Run(()=>selected.Recover(path));
        await Message(this,"已另存书稿。可在书架打开查看，原稿和当前编辑保持不变。\n"+path);
    }
}
