using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private ChapterDesk? _chapters;
    private readonly StackPanel _chapterTabs = new() { Orientation=Orientation.Horizontal };
    private readonly ComboBox _chapterStatus = new() { ItemsSource=ChapterDesk.StatusNames, Width=94, Margin=new Thickness(6,0,4,0) };
    private readonly Button _chapterBin = new() { Content="回收站" };
    private bool _updatingChapters;
    private long _viewportGeneration;

    private static Button DeskButton(string name,Action action)
    {
        var button=new Button { Content=name, Padding=new Thickness(9,4,9,4), Margin=new Thickness(0,0,3,0) };
        button.Click+=(_,_)=>action();
        return button;
    }

    private FrameworkElement BuildChapterBar()
    {
        var tree=DeskButton("分卷目录",()=>OpenChapterTree(false));
        _chapterBin.Click+=(_,_)=>OpenChapterTree(true);
        _chapterBin.Padding=new Thickness(9,4,9,4);
        _chapterStatus.ToolTip="当前章状态，随书稿保存";
        _chapterStatus.SelectionChanged+=(_,_) =>
        {
            if(_updatingChapters || _selected is not { Kind:"chapter" } chapter || _chapterStatus.SelectedIndex<0) return;
            int index=_chapterStatus.SelectedIndex;
            if(index==ChapterDesk.Status(chapter)) return;
            ChapterDesk.SetStatus(chapter,index);
            MarkDirty();
        };
        var row=new DockPanel { Margin=new Thickness(14,2,14,6) };
        DockPanel.SetDock(tree,Dock.Left);
        DockPanel.SetDock(_chapterBin,Dock.Right);
        DockPanel.SetDock(_chapterStatus,Dock.Right);
        row.Children.Add(tree);
        row.Children.Add(_chapterBin);
        row.Children.Add(_chapterStatus);
        row.Children.Add(new ScrollViewer { Content=_chapterTabs,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled });
        return row;
    }

    private void CaptureDesk()
    {
        if (_chapters==null || _selected==null) return;
        _chapters.Remember(_selected,ContentBox.CaretIndex,ContentBox.VerticalOffset);
    }

    private void EndDesk()
    {
        _viewportGeneration++;
        CaptureDesk();
        try { _chapters?.Persist(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { SetSaveStatus("本机写作位置未保存。"+ex.Message,true); }
        _chapters=null;
        _chapterTabs.Children.Clear();
    }

    private void RestoreDeskView()
    {
        var generation=++_viewportGeneration;
        if (_selected==null || _chapters==null) return;
        _chapters.Visit(_selected);
        var position=_chapters.Read(_selected);
        ContentBox.CaretIndex=position.Caret;
        Dispatcher.InvokeAsync(()=>
        {
            if(generation!=_viewportGeneration || ContentBox.CaretIndex!=position.Caret || ContentBox.SelectionLength!=0) return;
            ContentBox.ScrollToVerticalOffset(position.Top);
        },DispatcherPriority.Loaded);
    }

    private void RefreshChapterBar()
    {
        _chapterTabs.Children.Clear();
        if (_chapters==null || _store==null) return;
        _updatingChapters=true;
        try
        {
            var chapter=_selected?.Kind=="chapter";
            _chapterStatus.IsEnabled=chapter;
            _chapterStatus.SelectedIndex=chapter ? ChapterDesk.Status(_selected!) : -1;
            int deleted=_project.Entries.Count(e=>e.Kind==ChapterDesk.Bin);
            _chapterBin.Content=deleted==0?"回收站":$"回收站 · {deleted}";
            var tabs=_chapters.Tabs(_project);
            foreach(var item in tabs)
            {
                string id=item.Id;
                bool active=id==_selected?.Id;
                var tab=DeskButton(item.Title,()=>NavigateToEntry(id));
                tab.MaxWidth=168;
                tab.ToolTip=item.Title;
                if(active)
                {
                    tab.SetResourceReference(BackgroundProperty,"Selection");
                    tab.SetResourceReference(ForegroundProperty,"Accent");
                    tab.FontWeight=FontWeights.SemiBold;
                }
                _chapterTabs.Children.Add(tab);
                if(!active || tabs.Count>1)
                {
                    var close=DeskButton("×",()=>
                    {
                        if (_chapters==null || !Flush()) return;
                        var next=_chapters.Close(id);
                        if(_selected?.Id==id && next!=null) NavigateToEntry(next);
                        else RefreshChapterBar();
                    });
                    close.Padding=new Thickness(4,3,4,3);
                    close.ToolTip="关闭标签，保留章节";
                    _chapterTabs.Children.Add(close);
                }
                if(active) Dispatcher.InvokeAsync(()=>tab.BringIntoView(),DispatcherPriority.Loaded);
            }
        }
        finally { _updatingChapters=false; }
    }

    private void OpenChapterTree(bool bin)
    {
        if(_store==null || !CanSwitchProjects() || !Flush()) return;
        var win=new Window { Owner=this, Title=bin?"章节回收站":"分卷目录", Width=620,Height=610,MinWidth=505,MinHeight=340,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,Background=Background,Foreground=Foreground };
        var tree=new TreeView();
        TreeViewItem? selected=null;
        var groups=new List<TreeViewItem>();
        foreach(var group in ChapterDesk.Volumes(_project,bin))
        {
            var node=new TreeViewItem { Header=$"{group.Key}   ·   {group.Count()} 章",IsExpanded=true };
            groups.Add(node);
            foreach(var entry in group)
            {
                var text=$"{entry.Title}    ·    {ChapterDesk.StatusNames[ChapterDesk.Status(entry)]}";
                var child=new TreeViewItem { Header=text, Tag=entry.Id, ToolTip=entry.Title, Padding=new Thickness(4,6,4,6) };
                if(selected==null || entry.Id==_selected?.Id) selected=child;
                node.Items.Add(child);
            }
            tree.Items.Add(node);
        }
        bool purge=false;
        var apply=DeskButton(bin?"恢复本章":"打开章节",()=>win.DialogResult=true);
        var remove=DeskButton("移出回收站",()=>{purge=true; win.DialogResult=true;});
        remove.Visibility=bin?Visibility.Visible:Visibility.Collapsed;
        var cancel=DeskButton("关闭",()=>win.Close()); cancel.IsCancel=true;
        var hint=new TextBlock { Text=bin?"回收站随书稿和完整备份一起保存，正文导出不包含这些章节。":"展开分卷查看章节和状态，原有正文顺序保持不变。",
            TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,12) };
        apply.IsEnabled=remove.IsEnabled=false;
        tree.SelectedItemChanged+=(_,_)=>apply.IsEnabled=remove.IsEnabled=tree.SelectedItem is TreeViewItem { Tag:string };
        tree.MouseDoubleClick+=(_,_)=> { if(!bin && apply.IsEnabled) win.DialogResult=true; };
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0) };
        actions.Children.Add(DeskButton("展开",()=>groups.ForEach(x=>x.IsExpanded=true)));
        actions.Children.Add(DeskButton("折叠",()=>groups.ForEach(x=>x.IsExpanded=false)));
        actions.Children.Add(remove); actions.Children.Add(cancel); actions.Children.Add(apply);
        DockPanel.SetDock(hint,Dock.Top); DockPanel.SetDock(actions,Dock.Bottom);
        win.Content=new DockPanel { Margin=new Thickness(18), Children={hint,actions,tree} };
        if(selected==null) hint.Text=bin?"回收站为空。":"还没有章节。";
        else win.Loaded+=(_,_)=>{selected.IsSelected=true; selected.BringIntoView();};
        if(win.ShowDialog()!=true || tree.SelectedItem is not TreeViewItem { Tag:string id }) return;
        if(!bin) { NavigateToEntry(id); return; }
        if(purge && MessageBox.Show(this,"从回收站删除该章节？历史和完整备份中的内容仍会保留。",
            "移出回收站",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        var draft=_project.CreateSaveSnapshot();
        if(purge) ChapterDesk.Purge(draft,id); else ChapterDesk.Restore(draft,id);
        CommitToolProject(draft,purge?"已移出回收站":"已恢复章节",purge?null:id);
    }
}
