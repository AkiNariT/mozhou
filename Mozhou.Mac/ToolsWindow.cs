using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mozhou.Mac;

// The author can leave a long-running read at any time. Cancel old requests on
// selection changes and only let the most recent one populate the window.
internal abstract class ToolWindow : Window
{
    private CancellationTokenSource? request;
    private bool committing;
    protected readonly TextBlock Status = Label();
    protected ToolWindow(string title, double width = 900, double height = 640)
    {
        Title = title;
        Width = width;
        Height = height;
        MinWidth = Math.Min(760, width);
        MinHeight = Math.Min(500, height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Status.MaxLines = 3;
        Status.TextTrimming = TextTrimming.CharacterEllipsis;
        Closed += (_, _) => CancelScan();
        Closing += (_, e) => { if (committing) e.Cancel = true; };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && !committing)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    protected static TextBlock Label(string value = "", double size = 14) => new()
    {
        Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };

    protected static TextBox Input(string hint = "", string text = "") => new()
    {
        Watermark = hint, Text = text, VerticalContentAlignment = VerticalAlignment.Center
    };

    protected static ComboBox Options(string[] values) => new()
    {
        ItemsSource = values, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
    };

    protected static ListBox List<T>(Func<T, Control> present)
    {
        var list = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<T>((item, _) => item == null ? new TextBlock() : present(item))
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        return list;
    }

    protected static Grid Columns(string sizes, params Control[] children) => Divide(true, sizes, children);
    protected static Grid Rows(string sizes, params Control[] children) => Divide(false, sizes, children);
    private static Grid Divide(bool horizontal, string sizes, Control[] children)
    {
        var grid = new Grid();
        if (horizontal) grid.ColumnDefinitions = new ColumnDefinitions(sizes);
        else grid.RowDefinitions = new RowDefinitions(sizes);
        for (int i = 0; i < children.Length; i++)
        {
            var child = children[i];
            if (horizontal) Grid.SetColumn(child, i);
            else Grid.SetRow(child, i);
            if (i > 0) child.Margin = horizontal ? new Thickness(9, 0, 0, 0) : new Thickness(0, 9, 0, 0);
            grid.Children.Add(child);
        }
        return grid;
    }

    protected static Button Act(string title, Action run, bool primary = false)
    {
        var button = Ui.Button(title, run);
        return primary ? Ui.Primary(button) : button;
    }

    protected Button Submit(string title, Func<Task> run, bool primary = false)
        => Act(title, async () => await CommitAsync(run), primary);

    protected async Task CommitAsync(Func<Task> run)
    {
        if (committing || !IsVisible) return;
        committing = true;
        var root = Content as Control;
        if (root != null) root.IsEnabled = false;
        try { await run(); }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            committing = false;
            if (root != null) root.IsEnabled = true;
        }
    }

    protected void CancelScan()
    {
        request?.Cancel();
        request = null;
    }

    protected void Finish(bool accepted = true)
    {
        committing = false;
        Close(accepted);
    }

    protected Task<bool> ConfirmAsync(string title, string text, string action)
    {
        var window = new Window
        {
            Title = title, Width = 470, MinWidth = 350, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancel = Act("取消", () => window.Close(false));
        cancel.IsCancel = true;
        var prompt = Rows("Auto,Auto", Label(text, 15),
            Columns("*,Auto,Auto", new Border(), cancel, Act(action, () => window.Close(true), true)));
        prompt.Margin = new Thickness(24);
        window.Content = prompt;
        return window.ShowDialog<bool>(this);
    }

    protected async Task ScanAsync<T>(string pending, Func<CancellationToken, T> scan, Action<T> display)
    {
        CancelScan();
        using var next = request = new CancellationTokenSource();
        Status.Text = pending;
        try
        {
            var result = await Task.Run(() => scan(next.Token), next.Token);
            if (next == request) display(result);
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested) { }
        catch (Exception error) { if (next == request) Status.Text = error.Message; }
        finally { if (next == request) request = null; }
    }

    protected void LayoutBody(Control body, params Control[] actions)
    {
        var footer = Columns("*" + string.Concat(actions.Select(_ => ",Auto")), [Status, .. actions]);
        var panel = Rows("*,Auto", body, footer);
        panel.Margin = new Thickness(21, 19);
        Content = panel;
    }
}
