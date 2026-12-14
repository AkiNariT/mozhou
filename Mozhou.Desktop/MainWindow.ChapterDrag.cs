using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Mozhou.Core;

namespace Mozhou.Desktop;

internal readonly record struct ChapterDropPlan(string TargetId, bool InsertAfter, double Y)
{
    internal static bool After(double relativeY,double height) => relativeY>=height/2;
}

public partial class MainWindow
{
    private Point _dragOrigin;
    private NovelEntry? _pressedChapter;
    private NovelEntry? _draggingChapter;
    private long _lastScroll;
    private const string MoveFormat="Mozhou.Chapter.Move";
    private string? _dragToken;

    private bool CanReorder => _section=="chapter" && _store!=null && !_onShelf && string.IsNullOrWhiteSpace(SearchBox.Text);

    private void ChapterDown(object sender, MouseButtonEventArgs e)
    {
        _pressedChapter=null;
        if (!CanReorder || e.ClickCount!=1 || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(EntryList,source) is not ListBoxItem { DataContext: NovelEntry {Kind:"chapter"} chapter }) return;
        _dragOrigin=e.GetPosition(EntryList); _pressedChapter=chapter;
    }

    private void ChapterMotion(object sender, MouseEventArgs e)
    {
        if(e.LeftButton!=MouseButtonState.Pressed) { _pressedChapter=null; return; }
        if (_draggingChapter!=null || _pressedChapter is not { } chapter || !CanReorder || chapter!=_selected ||
            _connecting || _generating) return;
        var distance=e.GetPosition(EntryList)-_dragOrigin;
        if (Math.Abs(distance.X)<SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(distance.Y)<SystemParameters.MinimumVerticalDragDistance) return;
        _pressedChapter=null;
        e.Handled=true;
        _draggingChapter=chapter;
        _dragToken=Guid.NewGuid().ToString("N");
        try
        {
            var data=new DataObject(MoveFormat,_dragToken);
            DragDrop.DoDragDrop(EntryList,data,DragDropEffects.Move);
        }
        catch(Exception ex) { SetSaveStatus("未移动章节，"+ex.Message,true); }
        finally
        {
            ChapterInsert.Visibility=Visibility.Collapsed;
            _draggingChapter=null; _dragToken=null;
            if(EntryList.IsMouseCaptureWithin) Mouse.Capture(null);
        }
    }

    private ChapterDropPlan? DropAt(DragEventArgs e)
    {
        if(!CanReorder || _draggingChapter==null || _dragToken==null ||
            !e.Data.GetDataPresent(MoveFormat,false) || !Equals(e.Data.GetData(MoveFormat,false),_dragToken)) return null;
        return ChapterTarget(e.GetPosition(EntryList));
    }

    internal ChapterDropPlan? ChapterTarget(Point pos)
    {
        if (pos.X<0 || pos.X>EntryList.ActualWidth || pos.Y<0 || pos.Y>EntryList.ActualHeight) return null;
        // Test rendered rows, not the mouse capture owner. Adjacent rows each have
        // a small margin, so the insertion rule itself also needs a valid target.
        ListBoxItem? RowAt(double y)
        {
            if(y<0 || y>EntryList.ActualHeight) return null;
            var visual=VisualTreeHelper.HitTest(EntryList,new Point(pos.X,y))?.VisualHit;
            return visual==null ? null : ItemsControl.ContainerFromElement(EntryList,visual) as ListBoxItem;
        }
        var row=RowAt(pos.Y) ?? RowAt(pos.Y-4) ?? RowAt(pos.Y+4);
        if (row?.DataContext is NovelEntry {Kind:"chapter"} item)
        {
            var origin=row.TranslatePoint(new Point(),EntryList);
            bool after=ChapterDropPlan.After(pos.Y-origin.Y,row.ActualHeight);
            return new(item.Id,after,origin.Y+(after ? row.ActualHeight : 0));
        }
        int last=EntryList.Items.Count-1;
        if(last>=0 && EntryList.ItemContainerGenerator.ContainerFromIndex(last) is ListBoxItem end && end.DataContext is NovelEntry final)
        {
            var edge=end.TranslatePoint(new Point(0,end.ActualHeight),EntryList);
            if(pos.Y>=edge.Y && pos.X<=edge.X+end.ActualWidth) return new(final.Id,true,edge.Y);
        }
        return null;
    }

    private void ChapterOver(object sender, DragEventArgs e)
    {
        e.Handled=true; e.Effects=DragDropEffects.None;
        ChapterInsert.Visibility=Visibility.Collapsed;
        if (_draggingChapter==null) return;
        var y=e.GetPosition(EntryList).Y;
        if((y<20 || y>EntryList.ActualHeight-20) && Environment.TickCount64-_lastScroll>=90)
        {
            _lastScroll=Environment.TickCount64;
            var viewer=ListScroller(EntryList);
            if(y<20) viewer?.LineUp(); else viewer?.LineDown();
        }
        if(DropAt(e) is not { } plan) return;
        ChapterInsert.Margin=new Thickness(0,Math.Clamp(plan.Y-1,0,Math.Max(0,EntryList.ActualHeight-2)),0,0);
        ChapterInsert.Visibility=Visibility.Visible;
        e.Effects=DragDropEffects.Move;
    }

    private static ScrollViewer? ListScroller(DependencyObject node)
    {
        if(node is ScrollViewer scroll) return scroll;
        for(int n=0;n<VisualTreeHelper.GetChildrenCount(node);n++)
            if(ListScroller(VisualTreeHelper.GetChild(node,n)) is { } result) return result;
        return null;
    }

    private void ChapterLeave(object sender,DragEventArgs e) => ChapterInsert.Visibility=Visibility.Collapsed;

    private void ChapterDrop(object sender,DragEventArgs e)
    {
        e.Handled=true; e.Effects=DragDropEffects.None;
        ChapterInsert.Visibility=Visibility.Collapsed;
        if(_draggingChapter is { } source && DropAt(e) is { } plan && MoveChapter(source.Id,plan.TargetId,plan.InsertAfter))
            e.Effects=DragDropEffects.Move;
    }

    internal bool MoveChapter(string source,string target,bool after)
    {
        if(!CanReorder || !CanSwitchProjects() || !Flush()) return false;
        var draft=_project.CreateSaveSnapshot();
        if(!ChapterReview.Move(draft,source,target,after)) return false;
        return CommitToolProject(draft,"● 已调整章节顺序",source);
    }
}
