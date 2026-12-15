using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;

namespace Mozhou.Mac;

internal static class Ui
{
    internal static readonly IBrush Red = Brush.Parse("#AE4336");
    internal static readonly IBrush Green = Brush.Parse("#34685F");
    internal static Button Button(string label, Action run)
    {
        var button = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(6), Padding = new Thickness(11, 7) };
        button.Click += (_, _) => run();
        return button;
    }
    internal static Button Primary(Button button)
    {
        button.Background = Red;
        button.Foreground = Brushes.White;
        button.FontWeight = FontWeight.SemiBold;
        return button;
    }
    internal static StackPanel Row(params Control[] controls) => Stack(Orientation.Horizontal, controls);
    internal static StackPanel Column(params Control[] controls) => Stack(Orientation.Vertical, controls);
    private static StackPanel Stack(Orientation orientation, Control[] controls)
    {
        var panel = new StackPanel { Orientation = orientation, Spacing = 8 };
        foreach (var child in controls) panel.Children.Add(child);
        return panel;
    }
    internal static TextBlock Label(string text, double size = 14, bool bold = false) =>
        new() { Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal static Grid Layout(string rows, string columns, params (Control child, int row, int column)[] children)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(rows), ColumnDefinitions = new ColumnDefinitions(columns) };
        foreach (var (child, r, c) in children)
        {
            Grid.SetRow(child,r); Grid.SetColumn(child,c); grid.Children.Add(child);
        }
        return grid;
    }
    internal static Window Dialog(string title, double width, double height) =>
        new() { Title = title, Width = width, Height = height, MinWidth = Math.Min(360,width),
            MinHeight = Math.Min(176,height), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Padding = new Thickness(22) };
    private static async Task<bool> Alert(Window owner,string message,bool confirm)
    {
        var window = Dialog("墨舟", 460, 236);
        var buttons = Row();
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        if (confirm)
        {
            var cancel = Button("取消", () => window.Close(false));
            cancel.IsCancel = true;
            buttons.Children.Add(cancel);
            window.Opened += (_, _) => cancel.Focus();
        }
        buttons.Children.Add(Primary(Button(confirm ? "继续" : "知道了", () => window.Close(true))));
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 15 };
        window.Content = Layout("*,12,Auto","*", (new ScrollViewer { Content = text },0,0), (buttons,2,0));
        return await window.ShowDialog<bool>(owner);
    }
    internal static Task Message(Window owner,string text) => Alert(owner,text,false);
    internal static Task<bool> Confirm(Window owner,string text) => Alert(owner,text,true);
    internal static async Task<string?> Prompt(Window owner, string title, string initial = "")
    {
        var window = Dialog(title, 440, 200);
        var field = new TextBox { Text=initial };
        var ok = Primary(Button("确定", () => window.Close(field.Text ?? "")));
        ok.IsDefault = true;
        var cancel = Button("取消", () => window.Close());
        cancel.IsCancel = true;
        var actions = Row(cancel,ok);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        window.Content = Column(Label(title,16,true),field,actions);
        window.Opened += (_,_) => { field.Focus(); field.SelectAll(); };
        return await window.ShowDialog<string?>(owner);
    }
}
