using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private WritingBindings _bindings=new();
    private bool _typewriter, _scrollQueued;
    private void InstallWritingAids()
    {
        _bindings=WritingBindings.Load(DataRoot);
        _editor.PointerMoved+=(_,e)=>
        {
            if(!InBook || _entry?.Kind!="chapter" || e.GetCurrentPoint(_editor).Properties.IsLeftButtonPressed ||
               _editor.FindDescendantOfType<TextPresenter>() is not {} presenter)
            { ToolTip.SetTip(_editor,null);return; }
            var pos=e.GetPosition(presenter);
            var hit=presenter.TextLayout.HitTestPoint(pos);
            var caption=hit.IsInside ? WritingAids.Person(_project,_editor.Text??"",hit.CharacterHit.FirstCharacterIndex) : null;
            if(caption==null) ToolTip.SetTip(_editor,null);
            else if((ToolTip.GetTip(_editor) as TextBlock)?.Text!=caption)
                ToolTip.SetTip(_editor,new TextBlock{Text=caption,MaxWidth=320,TextWrapping=TextWrapping.Wrap});
        };
        _editor.PointerExited+=(_,_)=>ToolTip.SetTip(_editor,null);
        _editor.TextChanged+=(_,_)=>{ToolTip.SetTip(_editor,null);FollowLine();};
        _editor.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.CaretIndexProperty)FollowLine();};
    }
    private bool RunWritingShortcut(KeyEventArgs e)
    {
        if(!InBook || e.KeyModifiers is not (KeyModifiers.Meta|KeyModifiers.Shift) and not (KeyModifiers.Control|KeyModifiers.Shift))return false;
        switch(_bindings.Find(e.Key.ToString()))
        {
            case 0: if(_focus)ToggleFocus();ToggleReference();break;
            case 1: ToggleFocus();break;
            case 2: Run(ToggleTypewriter);break;
            case 3: Run(OpenContinuity);break;
            case 4: Run(OpenComparison);break;
            case 5: Run(OpenGoals);break;
            default:return false;
        }
        return true;
    }
    private Task ToggleTypewriter()
    {
        _typewriter=!_typewriter;
        _editor.Focus();
        if(_editor.FindDescendantOfType<TextPresenter>() is {} presenter)
            presenter.Margin=new Thickness(0,0,0,_typewriter ? Math.Max(0,_editor.Bounds.Height*.45) : 0);
        Status(_typewriter?"打字机模式已开启":"打字机模式已关闭");
        FollowLine();
        return Task.CompletedTask;
    }
    private void FollowLine()
    {
        if(!_typewriter || _populating || _scrollQueued || !_editor.IsFocused)return;
        _scrollQueued=true;
        Dispatcher.UIThread.Post(()=>
        {
            _scrollQueued=false;
            if(!InBook || !_typewriter || !_editor.IsFocused || _editor.SelectionStart!=_editor.SelectionEnd ||
               _editor.FindDescendantOfType<TextPresenter>() is not {} p ||
               _editor.FindDescendantOfType<ScrollViewer>() is not {} scroll || scroll.Viewport.Height<=0)return;
            var margin=Math.Round(scroll.Viewport.Height*.45);
            if(Math.Abs(p.Margin.Bottom-margin)>1)p.Margin=new Thickness(0,0,0,margin);
            var line=p.TextLayout.HitTestTextPosition(p.CaretIndex);
            scroll.Offset=new Vector(0,Math.Clamp(line.Center.Y-scroll.Viewport.Height*.55,0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height)));
        },DispatcherPriority.Background);
    }
    private async Task ShortcutDialog()
    {
        var win=Dialog("自定义快捷键",460,490);
        var panel=Column(Label("附加快捷键使用 ⌘ + Shift + 字母",15,true));
        var controls=WritingBindings.Actions.Select((title,i)=>
        {
            var choice=new ComboBox {ItemsSource=WritingBindings.Keys.Select(k=>k==""?"未设置":k).ToArray(),Width=128,
                SelectedIndex=Array.IndexOf(WritingBindings.Keys,_bindings.Get(i))};
            panel.Children.Add(Layout("Auto","*,Auto",(Label(title),0,0),(choice,0,1)));
            return choice;
        }).ToArray();
        var error=new TextBlock {TextWrapping=TextWrapping.Wrap};
        panel.Children.Add(error);
        var save=Primary(Button("保存",()=>
        {
            try
            {
                var next=new WritingBindings();
                for(int i=0;i<controls.Length;i++)next.Set(i,WritingBindings.Keys[controls[i].SelectedIndex]);
                next.Save(DataRoot);_bindings=next;win.Close();
            }
            catch(Exception ex){error.Text=ex.Message;}
        }));
        var buttons=Row(Button("取消",win.Close),save);
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        win.Content=Layout("*,10,Auto","*",(new ScrollViewer {Content=panel},0,0),(buttons,2,0));
        await win.ShowDialog(this);
    }
}
