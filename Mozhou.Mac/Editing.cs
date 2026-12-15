using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private void WireEditing()
    {
        _entries.SelectionChanged+=(_,_) =>
        {
            if(!_populating && _entries.SelectedItem is NovelEntry e && _entry!=e) Display(e);
        };
        _filter.PropertyChanged+=(_,a) =>
        {
            if(a.Property==TextBox.TextProperty && !_populating && InBook) Populate(_entry?.Id);
        };
        foreach (var box in Fields())
            box.PropertyChanged+=(_,a) =>
            {
                if(a.Property!=TextBox.TextProperty || _populating || _entry==null || !InBook) return;
                string value=box.Text??"";
                if(box==_title) _entry.Title=value;
                if(box==_summary) _entry.Summary=value;
                if(box==_group) _entry.Group=value;
                if(box==_tags) _entry.Tags=value;
                if(box==_editor)
                {
                    var old=_statistics.GetEntryStatistics(_entry).WordCount;
                    _entry.Content=value;
                    if(_entry.Kind=="chapter") TrackWriting(_statistics.GetEntryStatistics(_entry).WordCount-old);
                }
                _entry.UpdatedAt=DateTimeOffset.Now;
                Changed();
            };
        WireChapterDrag();
    }
    private TextBox[] Fields() => [_editor,_title,_group,_summary,_tags];

    private void Section(string key)
    {
        if(!InBook || !Sections.ContainsKey(key)) return;
        _section=key; ResetFilter(); Populate(_chapters?.Last(key));
    }
    private void ResetFilter()
    {
        _populating=true;
        try{ _filter.Text=""; }
        finally{_populating=false;}
    }
    private void RefreshBook()
    {
        if (!InBook) return;
        Title=_project.Title+" · 墨舟";
        _bookTitle.Text=_project.Title;
        ToolTip.SetTip(_bookTitle,_store.Location);
        ResetFilter();
        Populate(_entry?.Id ?? _chapters?.Last(_section));
    }
    private void Populate(string? id, bool keepEditor=false)
    {
        _heading.Text=Sections[_section];
        foreach(var (kind,button) in _sectionButtons)
        {
            if(kind==_section){button.Background=Green; button.Foreground=Brushes.White;}
            else {button.ClearValue(BackgroundProperty); button.ClearValue(ForegroundProperty);}
        }
        string search=(_filter.Text??"").Trim();
        bool Has(string value)=>value.Contains(search,StringComparison.OrdinalIgnoreCase);
        var items=_project.Entries.Where(e=>e.Kind==_section &&
            (search.Length==0 || Has(e.Title) || Has(e.Group) || Has(e.Tags) || Has(e.Summary) || Has(e.Content))).ToList();
        var selected=items.Find(i=>i.Id==id);
        if(!keepEditor) selected??=items.FirstOrDefault();
        _populating=true;
        try { _entries.ItemsSource=items; _entries.SelectedItem=selected; }
        finally{_populating=false;}
        if(!keepEditor) Display(selected);
        else RefreshChapterBar();
        if(selected!=null && !keepEditor) _entries.ScrollIntoView(selected);
    }
    private void Display(NovelEntry? entry)
    {
        bool change=entry!=_entry;
        if(change) CaptureDesk();
        _entry=entry;
        _populating=true;
        try
        {
            void Assign(TextBox box,string? text)
            {
                if(!change && (box.Text??"")== (text??"")) return;
                box.IsUndoEnabled=false;
                box.Text=text??"";
                box.CaretIndex=0;
                box.IsUndoEnabled=true;
            }
            Assign(_title,entry?.Title); Assign(_group,entry?.Group); Assign(_tags,entry?.Tags);
            Assign(_summary,entry?.Summary); Assign(_editor,entry?.Content);
            _group.Watermark=_section switch { "chapter"=>"所属分卷", "character"=>"所属阵营或身份", _=>"分类" };
            _sheet.IsVisible=entry!=null; _empty.IsVisible=entry==null;
        }
        finally{_populating=false;}
        if(change) RestoreDeskView();
        RefreshChapterBar();
        RefreshGallery(); UpdateStats(); Reflow();
        RefreshReferencePane();
    }
    private void Navigate(NovelEntry entry,int start=0,int length=0)
    {
        if(!InBook || !Sections.ContainsKey(entry.Kind) || !_project.Entries.Any(e=>e.Id==entry.Id)) return;
        _section=entry.Kind; ResetFilter(); Populate(entry.Id);
        Highlight(_editor,start,length);
    }
    private static void Highlight(TextBox box,int start,int length)
    {
        int n=box.Text?.Length??0;
        box.Focus();
        box.CaretIndex=Math.Clamp(start+length,0,n);
        box.SelectionStart=Math.Clamp(start,0,n);
        box.SelectionEnd=Math.Clamp(start+length,0,n);
    }
    private void RevealField(SearchHit hit,int index)
    {
        var entry=_project.Entries.Find(e=>e.Id==hit.Id);
        if(entry==null)
        {
            var text=new TextBox {Text=hit.Text,IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap};
            var details=Dialog(hit.Heading,540,360);
            details.Content=text;
            details.Opened+=(_,_)=>Highlight(text,hit.Position(index),hit.Query.Length);
            _=details.ShowDialog(this);
            return;
        }
        Navigate(entry);
        var box=hit.Field switch {TextPart.Title=>_title, TextPart.Group=>_group, TextPart.Summary=>_summary,
            TextPart.Tags=>_tags, _=>_editor};
        if(box!=_title && box!=_editor){_focus=false; Reflow(); _meta.IsExpanded=true;}
        Highlight(box,hit.Position(index),hit.Query.Length);
    }
    private void UpdateStats(bool reminder=true)
    {
        if(!InBook) return;
        var current=_statistics.GetEntryStatistics(_entry);
        _counts.Text=$"{current.WordCount:N0} 字  ·  {current.ParagraphCount:N0} 段      全书 {_statistics.GetChapterWordCount(_project):N0} 字";
        _goal.Content=GoalSummary();
        if(!reminder) return;
        string summary=ForeshadowSummary();
        _reminder.IsVisible=summary.Length>0;
        _reminder.Text="伏笔   "+summary;
    }
    private async Task AddEntry()
    {
        if(!InBook) return;
        var entry=ProjectContent.CreateEntry(_section);
        if(await Prompt(this,"新建"+Sections[_section],entry.Title) is not { } name || string.IsNullOrWhiteSpace(name)) return;
        entry.Title=name.Trim();
        if(_section=="character")
        {
            int count=_project.Entries.Count(e=>e.Kind=="character");
            entry.X=70+count%3*235; entry.Y=70+count/3*180;
        }
        _project.Entries.Add(entry); Changed(); Navigate(entry); await FlushAsync();
    }
    private async Task DeleteEntry()
    {
        if(_entry is not { } item || !CanSwitch() || !await FlushAsync()) return;
        if(!await Confirm(this,item.Kind=="chapter"
            ? $"把「{item.Title}」移到回收站？正文、参考图与章节状态仍会保存在书稿中，可单独恢复。"
            : $"删除「{item.Title}」及关联关系？可从保存历史恢复。")) return;
        var draft=_project.CreateSaveSnapshot();
        if(item.Kind=="chapter")
        {
            ChapterDesk.Recycle(draft,item.Id);
            await CommitToolProject(draft,"章节已移入回收站");
            return;
        }
        draft.Entries.RemoveAll(e=>e.Id==item.Id);
        draft.Relations.RemoveAll(r=>r.FromId==item.Id || r.ToId==item.Id);
        foreach(var other in draft.Entries) other.LinkedIds.RemoveAll(id=>id==item.Id);
        await CommitToolProject(draft,"已删除条目");
    }
    private async Task Move(int by)
    {
        if(_entry==null || !CanSwitch() || !string.IsNullOrWhiteSpace(_filter.Text) || !await FlushAsync()) return;
        var draft=_project.CreateSaveSnapshot();
        var peers=draft.Entries.Where(i=>i.Kind==_section).ToList();
        int i=peers.FindIndex(e=>e.Id==_entry.Id), j=i+by;
        if(i<0||j<0||j>=peers.Count) return;
        int a=draft.Entries.IndexOf(peers[i]),b=draft.Entries.IndexOf(peers[j]);
        (draft.Entries[a],draft.Entries[b])=(draft.Entries[b],draft.Entries[a]);
        await CommitToolProject(draft,"已调整条目顺序");
    }
    private async Task Reorder(string source,string target,bool after)
    {
        if(!InBook || !CanSwitch() || _section!="chapter" || !string.IsNullOrWhiteSpace(_filter.Text) || !await FlushAsync()) return;
        var draft=_project.CreateSaveSnapshot();
        if(ChapterReview.Move(draft,source,target,after) && await CommitToolProject(draft,"已调整章节顺序"))
            Navigate(draft.Entries.Single(e=>e.Id==source));
    }
    private void WireChapterDrag()
    {
        string? source=null;
        Point origin=default;
        bool dragging=false;
        ListBoxItem? RowAt(PointerEventArgs e) =>
            (_entries.InputHitTest(e.GetPosition(_entries)) as Visual)?.FindAncestorOfType<ListBoxItem>(true);
        _entries.AddHandler(PointerPressedEvent, (_,e)=>
        {
            source=null; dragging=false;
            if(_section!="chapter" || !string.IsNullOrWhiteSpace(_filter.Text) || !e.GetCurrentPoint(_entries).Properties.IsLeftButtonPressed) return;
            source=(RowAt(e)?.DataContext as NovelEntry)?.Id;
            origin=e.GetPosition(_entries);
        },RoutingStrategies.Tunnel,true);
        _entries.AddHandler(PointerMovedEvent,(_,e)=>
        {
            if(source==null || !e.GetCurrentPoint(_entries).Properties.IsLeftButtonPressed) return;
            var point=e.GetPosition(_entries);
            if(!dragging && Math.Abs(point.Y-origin.Y)<6) return;
            if(!dragging){dragging=true; e.Pointer.Capture(_entries);}
            if(RowAt(e) is { DataContext:NovelEntry entry } row)
                Status("拖到「"+entry.Title+"」"+(e.GetPosition(row).Y>row.Bounds.Height/2?"之后":"之前"));
            if(_entries.FindDescendantOfType<ScrollViewer>() is {} viewer)
            {
                if(point.Y<18) viewer.LineUp();
                else if(point.Y>_entries.Bounds.Height-18) viewer.LineDown();
            }
            e.Handled=true;
        },RoutingStrategies.Tunnel,true);
        _entries.AddHandler(PointerReleasedEvent,(_,e)=>
        {
            if(!dragging || source==null) {source=null;return;}
            string id=source; source=null; dragging=false; e.Handled=true;
            var row=RowAt(e);
            e.Pointer.Capture(null);
            if(row?.DataContext is NovelEntry target)
            {
                bool after=e.GetPosition(row).Y>=row.Bounds.Height/2;
                Run(()=>Reorder(id,target.Id,after));
            }
        },RoutingStrategies.Tunnel,true);
    }
}
