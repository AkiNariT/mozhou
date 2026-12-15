using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private ChapterDesk? _chapters;
    private readonly StackPanel _chapterTabs = new() { Orientation=Orientation.Horizontal, Spacing=4 };
    private readonly ComboBox _chapterStatus = new() { ItemsSource=ChapterDesk.StatusNames, Width=98, MinHeight=27, Padding=new(8,3) };
    private readonly Button _chapterBin = new() { Content="回收站" };
    private bool _updatingChapters;
    private long _viewportGeneration;

    private Control BuildChapterBar()
    {
        var tree = Button("分卷目录",()=>Run(()=>OpenChapterTree(false)));
        _chapterBin.Click+=(_,_)=>Run(()=>OpenChapterTree(true));
        foreach(var button in new[]{tree,_chapterBin})
            button.Padding = new Thickness(9,3);
        ToolTip.SetTip(_chapterStatus,"当前章状态，随书稿保存");
        _chapterStatus.SelectionChanged+=(_,_) =>
        {
            if(_updatingChapters || _entry is not { Kind:"chapter" } chapter || _chapterStatus.SelectedIndex<0) return;
            var index=_chapterStatus.SelectedIndex;
            if(index==ChapterDesk.Status(chapter)) return;
            ChapterDesk.SetStatus(chapter,index);
            Changed();
        };
        var strip = new ScrollViewer
        {
            Content=_chapterTabs, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled
        };
        var row = Layout("Auto","Auto,*,Auto,Auto",(tree,0,0),(strip,0,1),(_chapterStatus,0,2),(_chapterBin,0,3));
        row.Margin = new Thickness(14,1,14,6);
        row.ColumnSpacing=8;
        return row;
    }

    private void CaptureDesk()
    {
        if (_chapters==null || _entry==null) return;
        var viewport=_editor.FindDescendantOfType<ScrollViewer>();
        _chapters.Remember(_entry,_editor.CaretIndex,viewport?.Offset.Y??0);
    }

    private void EndDesk()
    {
        _viewportGeneration++;
        CaptureDesk();
        try { _chapters?.Persist(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Status("本机写作位置保存失败。"+ex.Message); }
        _chapters=null;
        _chapterTabs.Children.Clear();
    }

    private void RestoreDeskView()
    {
        var generation=++_viewportGeneration;
        if (_entry==null || _chapters==null) return;
        _chapters.Visit(_entry);
        var position=_chapters.Read(_entry);
        _editor.CaretIndex=position.Caret;
        if(position.Top==0) return;
        Dispatcher.UIThread.Post(()=>
        {
            if(generation!=_viewportGeneration || _editor.CaretIndex!=position.Caret || _editor.SelectionStart!=_editor.SelectionEnd) return;
            if(_editor.FindDescendantOfType<ScrollViewer>() is {} v)
                v.Offset = new Vector(0,Math.Min(position.Top,Math.Max(0,v.Extent.Height-v.Viewport.Height)));
        },DispatcherPriority.Loaded);
    }

    private void OpenTab(string id)
    {
        if(_running || _transition || _closing || !InBook) return;
        if(!_project.Entries.Exists(e=>e.Kind=="chapter" && e.Id==id)) return;
        _section="chapter"; ResetFilter(); Populate(id);
        _editor.Focus();
    }

    private void RefreshChapterBar()
    {
        _chapterTabs.Children.Clear();
        if (_chapters==null || !InBook) return;
        _updatingChapters=true;
        try
        {
            var chapter=_entry?.Kind=="chapter";
            _chapterStatus.IsEnabled=chapter;
            _chapterStatus.SelectedIndex=chapter ? ChapterDesk.Status(_entry!) : -1;
            int deleted=_project.Entries.Count(e=>e.Kind==ChapterDesk.Bin);
            _chapterBin.Content=deleted==0?"回收站":$"回收站 · {deleted}";
            var tabs=_chapters.Tabs(_project);
            foreach(var item in tabs)
            {
                string id=item.Id;
                bool active=id==_entry?.Id;
                var tab=Button(item.Title,()=>OpenTab(id));
                tab.MaxWidth=168; tab.Padding=new Thickness(9,3); tab.FontSize=13;
                ToolTip.SetTip(tab,item.Title);
                if(active) {tab.Background=Green;tab.Foreground=Brushes.White;}
                var card=Row(tab);card.Spacing=0;
                if(!active || tabs.Count>1)
                {
                    var close=Button("×",()=>
                    {
                        if (_running || _transition || _closing || _chapters==null) return;
                        var next=_chapters.Close(id);
                        if(_entry?.Id==id && next!=null) OpenTab(next);
                        else RefreshChapterBar();
                    });
                    close.Padding=new Thickness(4,3); ToolTip.SetTip(close,"关闭标签，保留章节");
                    card.Children.Add(close);
                }
                _chapterTabs.Children.Add(card);
                if(active) Dispatcher.UIThread.Post(()=>card.BringIntoView(),DispatcherPriority.Loaded);
            }
        }
        finally { _updatingChapters=false; }
    }

    private async Task OpenChapterTree(bool bin)
    {
        if(!InBook || !await SafeToLeave()) return;
        var win=Dialog(bin?"章节回收站":"分卷目录",620,610);
        var tree=new TreeView();
        TreeViewItem? selected=null;
        var groups=new List<TreeViewItem>();
        foreach(var group in ChapterDesk.Volumes(_project,bin))
        {
            var node=new TreeViewItem { Header=$"{group.Key}   ·   {group.Count()} 章",IsExpanded=true };
            groups.Add(node);
            foreach(var entry in group)
            {
                var title=Label($"{entry.Title}    ·    {ChapterDesk.StatusNames[ChapterDesk.Status(entry)]}");
                var child=new TreeViewItem { Header=title, Tag=entry.Id };
                ToolTip.SetTip(child,entry.Title);
                if(selected==null || entry.Id==_entry?.Id) selected=child;
                node.Items.Add(child);
            }
            tree.Items.Add(node);
        }
        var apply=Primary(Button(bin?"恢复本章":"打开章节",()=>win.Close("open")));
        var remove=Button("移出回收站",()=>win.Close("purge"));
        remove.IsVisible=bin;
        var cancel=Button("关闭",()=>win.Close()); cancel.IsCancel=true;
        var hint=Label(bin?"回收站随书稿和完整备份一起保存，正文导出不包含这些章节。":"展开分卷查看章节和状态，原有正文顺序保持不变。",13);
        apply.IsEnabled=remove.IsEnabled=false;
        tree.SelectionChanged+=(_,_)=>apply.IsEnabled=remove.IsEnabled=tree.SelectedItem is TreeViewItem { Tag:string };
        tree.DoubleTapped+=(_,_)=> { if(!bin && apply.IsEnabled) win.Close("open"); };
        var actions=Row(Button("展开",()=>groups.ForEach(x=>x.IsExpanded=true)),
            Button("折叠",()=>groups.ForEach(x=>x.IsExpanded=false)),remove,cancel,apply);
        win.Content=Layout("Auto,10,*,12,Auto","*",(hint,0,0),(tree,2,0),(actions,4,0));
        if(selected==null) hint.Text=bin?"回收站为空。":"还没有章节。";
        else win.Opened+=(_,_)=> { selected.IsSelected=true; tree.SelectedItem=selected; selected.BringIntoView(); };
        var result=await win.ShowDialog<string?>(this);
        if(result==null || tree.SelectedItem is not TreeViewItem {Tag:string id}) return;
        if(bin)
        {
            var removeForever=result=="purge";
            if(removeForever && !await Confirm(this,"从回收站删除该章节？历史和完整备份中的内容仍会保留。")) return;
            var draft=_project.CreateSaveSnapshot();
            if(removeForever) ChapterDesk.Purge(draft,id); else ChapterDesk.Restore(draft,id);
            if(!await CommitToolProject(draft,removeForever?"已移出回收站":"已恢复章节") || removeForever) return;
        }
        _section="chapter"; ResetFilter(); Populate(id); _editor.Focus();
    }
}
