using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private WritingBindings _writingBindings=new();
    private bool _typewriter, _scrollQueued;

    private void InstallWritingAids()
    {
        _writingBindings=WritingBindings.Load(SettingsStore.DataRoot);
        ContentBox.MouseMove+=(_,e)=>
        {
            if(_selected?.Kind!="chapter" || e.LeftButton==MouseButtonState.Pressed)
            { ContentBox.ToolTip=null; return; }
            int index=ContentBox.GetCharacterIndexFromPoint(e.GetPosition(ContentBox),false);
            string? caption=WritingAids.Person(_project, ContentBox.Text, index);
            if (caption==null) ContentBox.ToolTip=null;
            else if((ContentBox.ToolTip as TextBlock)?.Text!=caption)
                ContentBox.ToolTip=new TextBlock { Text=caption,MaxWidth=320, TextWrapping=TextWrapping.Wrap };
        };
        ContentBox.MouseLeave+=(_,_)=>ContentBox.ToolTip=null;
        ContentBox.TextChanged+=(_,_)=>{ContentBox.ToolTip=null; FollowLine();};
        ContentBox.SelectionChanged+=(_,_)=>FollowLine();
        PreviewKeyDown+=(_,e)=>
        {
            if(e.Handled || e.IsRepeat || _store==null || Keyboard.Modifiers!=(ModifierKeys.Control|ModifierKeys.Shift))return;
            int action=_writingBindings.Find(e.Key.ToString());
            if(action<0)return;
            e.Handled=true;
            switch(action)
            {
                case 0: ToggleReference(this,e);break;
                case 1: FocusClick(this,e);break;
                case 2: ToggleTypewriter(this,e);break;
                case 3: ContinuityClick(this,e);break;
                case 4: CompareChaptersClick(this,e);break;
                case 5: GoalsClick(this,e);break;
            }
        };
    }

    private void ToggleTypewriter(object sender,RoutedEventArgs e)
    {
        _typewriter=!_typewriter;
        TypewriterMenu.IsChecked=_typewriter;
        ContentBox.Margin=new Thickness(0,0,0,_typewriter ? Math.Min(150,Math.Max(0,ContentBox.ActualHeight*.32)) : 0);
        ContentBox.Focus(); FollowLine();
    }

    private void FollowLine()
    {
        if(!_typewriter || _loading || _scrollQueued || !ContentBox.IsKeyboardFocused || ContentBox.SelectionLength>0)return;
        _scrollQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(()=>
        {
            _scrollQueued=false;
            if(!_typewriter || !ContentBox.IsVisible || !ContentBox.IsKeyboardFocused || ContentBox.SelectionLength!=0)return;
            var line=ContentBox.GetRectFromCharacterIndex(ContentBox.CaretIndex);
            if(!line.IsEmpty && ContentBox.ViewportHeight>0)
                ContentBox.ScrollToVerticalOffset(Math.Max(0,ContentBox.VerticalOffset+line.Top+line.Height/2-ContentBox.ViewportHeight*.55));
        }));
    }

    private void ShortcutClick(object sender,RoutedEventArgs args)
    {
        var window=new Window{Title="自定义快捷键",Owner=this,Width=440,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        var body=new StackPanel{Margin=new Thickness(24)};
        window.Content=body;
        body.Children.Add(new TextBlock {Text="附加快捷键使用 Ctrl + Shift + 字母",Margin=new Thickness(0,0,0,14)});
        var choices=WritingBindings.Actions.Select((label,i)=>
        {
            var row=new DockPanel{Margin=new Thickness(0,4,0,4)};
            var box=new ComboBox{Width=120,ItemsSource=WritingBindings.Keys.Select(k=>k==""?"未设置":k).ToArray(),
                SelectedIndex=Array.IndexOf(WritingBindings.Keys,_writingBindings.Get(i))};
            DockPanel.SetDock(box,Dock.Right);row.Children.Add(box);
            row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
            body.Children.Add(row);
            return box;
        }).ToArray();
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        var save=new Button{Content="保存",IsDefault=true};
        save.Click+=(_,_)=>
        {
            try
            {
                var next=new WritingBindings();
                for(int i=0;i<choices.Length;i++)next.Set(i,WritingBindings.Keys[choices[i].SelectedIndex]);
                next.Save(SettingsStore.DataRoot);_writingBindings=next;window.DialogResult=true;
            }
            catch(Exception ex){MessageBox.Show(window,ex.Message,"无法保存快捷键");}
        };
        footer.Children.Add(new Button{Content="取消",IsCancel=true,Margin=new Thickness(0,0,8,0)});
        footer.Children.Add(save);body.Children.Add(footer);window.ShowDialog();
    }

    private bool? ReviewExport()
    {
        var review=PublicationReview.Scan(_project);
        bool? typeset=null;
        var window=new Window{Title="导出前检查",Owner=this,Width=530,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, ResizeMode=ResizeMode.NoResize};
        var panel=new StackPanel{Margin=new Thickness(24)};
        panel.Children.Add(new TextBlock{Text=review.Report,TextWrapping=TextWrapping.Wrap,LineHeight=24});
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
        row.Children.Add(new Button{Content="取消",IsCancel=true});
        foreach(bool apply in new[]{true,false})
        {
            var button=new Button{Content=apply?"统一排版":"保留原样",IsDefault=!apply,Margin=new Thickness(8,0,0,0)};
            button.Click+=(_,_)=>{typeset=apply;window.DialogResult=true;};
            row.Children.Add(button);
        }
        panel.Children.Add(row);window.Content=panel;window.ShowDialog();return typeset;
    }
}
