using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Mozhou.Core;

namespace Mozhou.Desktop;

internal partial class FactExtractionWindow : Window
{
    private readonly NovelProject _project;
    private readonly FactRequest _request;
    private readonly Func<string, CancellationToken, Task<string>> _generate;
    private readonly Func<IReadOnlyList<ExtractedFact>, bool> _commit;
    private CancellationTokenSource? _pending;
    private bool _closing;

    internal FactExtractionWindow(NovelProject project, FactRequest request, string scope,
        Func<string, CancellationToken, Task<string>> generate, Func<IReadOnlyList<ExtractedFact>, bool> commit)
    {
        InitializeComponent();
        _project = project; _request = request; _generate = generate; _commit = commit;
        Explanation.Text = $"{scope} · 仅发送下面的提取指令和原文，不附带其他资料或聊天记录。提取会使用当前账号额度。";
        Preview.Text = request.Prompt;
        Status.Text = request.Clipped
            ? $"内容较长，仅发送开头 {request.Source.Length:N0} 个字符。可取消后选中其他段落分批提取。"
            : "提取结果需勾选确认后才会写入。";
        Closing += ClosingWindow;
    }

    private void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (_pending == null) return;
        e.Cancel = true; _closing = true;
        Status.Text = "正在停止提取…"; _pending.Cancel();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Close();

    private async void ExtractClick(object sender, RoutedEventArgs e)
    {
        if (_pending != null) return;
        using var token = new CancellationTokenSource();
        _pending = token;
        ExtractAction.IsEnabled = false; CancelAction.Content = "停止";
        Status.Text = "正在提取人物、世界观和需要跨章记住的事实…";
        try
        {
            var answer = await _generate(_request.Prompt, token.Token);
            token.Token.ThrowIfCancellationRequested();
            var facts = FactExtraction.Parse(answer, _request, _project);
            if (facts.Count == 0)
            {
                Status.Text = "没有可新增的资料。已略过同名条目及缺少原文依据的内容。";
                return;
            }
            Heading.Text = "核对提取结果";
            Explanation.Text = "请对照引文勾选要保留的条目。AI 可能理解有误。同类同名条目和无法核对的引文已略过。";
            foreach (var fact in facts) AddFact(fact);
            Review.Visibility = ImportAction.Visibility = Visibility.Visible;
            Preview.Visibility = ExtractAction.Visibility = Visibility.Collapsed;
            UpdateSelection();
        }
        catch (OperationCanceledException) { Status.Text = "已停止提取。"; }
        catch (Exception error) { Status.Text = "提取未完成。" + FactExtraction.Clip(error.Message, 180); }
        finally
        {
            _pending = null;
            ExtractAction.IsEnabled = true; CancelAction.Content = "取消";
            if (_closing) Close();
        }
    }

    private void AddFact(ExtractedFact fact)
    {
        var panel = new StackPanel { Margin = new Thickness(2, 4, 12, 10) };
        panel.Children.Add(new TextBlock { Text = $"{fact.Label}   {fact.Title}", FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Accent") });
        panel.Children.Add(new TextBlock { Text = fact.Content, TextWrapping = TextWrapping.Wrap, LineHeight = 22,
            Margin = new Thickness(0, 6, 0, 4) });
        panel.Children.Add(new TextBlock { Text = "原文  “" + fact.Quote + "”", Foreground = (Brush)FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 20 });
        panel.Children.Add(new Border { Background = (Brush)FindResource("Line"), Height = 1, Margin = new Thickness(0, 12, 0, 0) });
        var choice = new CheckBox { Content = panel, Tag = fact, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetName(choice, fact.Label + " " + fact.Title);
        choice.Checked += (_, _) => UpdateSelection(); choice.Unchecked += (_, _) => UpdateSelection();
        Candidates.Children.Add(choice);
    }

    private List<ExtractedFact> Selected() => Candidates.Children.OfType<CheckBox>()
        .Where(c => c.IsChecked == true).Select(c => (ExtractedFact)c.Tag).ToList();

    private void UpdateSelection()
    {
        var count = Selected().Count;
        ImportAction.IsEnabled = count > 0;
        Status.Text = $"已选 {count} / {Candidates.Children.Count} 项。写入后可在对应栏目编辑。";
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        var selected = Selected();
        if (selected.Count == 0) return;
        try
        {
            if (_commit(selected)) DialogResult = true;
            else Status.Text = "未写入，请检查保存状态。";
        }
        catch (Exception error) { Status.Text = "写入未完成。" + FactExtraction.Clip(error.Message, 180); }
    }
}
