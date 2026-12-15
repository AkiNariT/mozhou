using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private bool _referenceOpen, _bindingSources;
    private readonly TextBox _referenceSearch = new() { Watermark = "查找标题、分类或标签" };
    private readonly ComboBox _referenceSource = new() { HorizontalAlignment=HorizontalAlignment.Stretch };
    private readonly TextBox _referenceText = new() { Name = "ReferenceText", IsReadOnly=true, IsUndoEnabled=false,
        AcceptsReturn=true, TextWrapping=TextWrapping.Wrap, FontSize=15, LineHeight=26,
        VerticalContentAlignment=VerticalAlignment.Top, BorderThickness=new(0), Background=Brushes.Transparent };
    private readonly Control _referencePane, _chapterHost;
    private readonly Button _referenceToggle;

    private Control BuildReferencePane()
    {
        _referenceSearch.TextChanged+=(_,_)=>RefreshReferencePane();
        _referenceSource.SelectionChanged+=(_,_)=>UpdateReferenceText();
        _editor.TextChanged+=(_,_)=>{
            if(_referenceOpen && _entry?.Id==(_referenceSource.SelectedItem as DeskReference)?.Id) UpdateReferenceText();
        };
        var pane=Layout("Auto,Auto,Auto,*","*",(Label("资料对照 · 只读",17,true),0,0),(_referenceSearch,1,0),
            (_referenceSource,2,0),(_referenceText,3,0));
        pane.Margin=new(14,16); pane.RowSpacing=12;
        return pane;
    }
    private void ToggleReference()
    {
        _referenceOpen=!_referenceOpen;
        if(_referenceOpen)_chatVisible=false;
        Reflow();
        RefreshReferencePane();
    }
    private void ShowAssistantPanel()
    {
        _focus=false;_referenceOpen=false;_chatVisible=true;Reflow();
    }
    private void RefreshReferencePane()
    {
        if(!InBook || !_referenceOpen || _bindingSources)return;
        var id=(_referenceSource.SelectedItem as DeskReference)?.Id;
        var sources=DeskReference.List(_project,_referenceSearch.Text??"");
        _bindingSources=true;
        try
        {
            _referenceSource.ItemsSource=sources;
            _referenceSource.SelectedItem=sources.Find(item=>item.Id==id)??sources.FirstOrDefault();
        }
        finally { _bindingSources=false; }
        UpdateReferenceText();
    }
    private void UpdateReferenceText()
    {
        if(_bindingSources)return;
        var source=_referenceSource.SelectedItem as DeskReference;
        _referenceText.Text=source==null?(_referenceOpen?"未找到匹配的资料。":""):
            source.Id==_entry?.Id?_editor.Text:source.Text;
    }
    private void ClearReferencePane()
    {
        _referenceOpen=false;_referenceSource.ItemsSource=null;
        _referenceSearch.Text="";_referenceText.Text="";
    }
}
