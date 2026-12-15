using System.Windows;
using System.Windows.Controls;
using Mozhou.Codex;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private async void ContinuityClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        var review = new Continuity(_project, _selected?.Id);
        if (review.Chapters.Length == 0) { MessageBox.Show(this, "请先新建章节。", "剧情核对与摘要"); return; }
        var api = _api;
        var client = _codex;
        Func<string,CancellationToken,Task<string>>? generate = null;
        string destination = "未连接服务。请先在写作搭档中启用模型。";
        if ((api != null || client?.IsConnected == true) && ModelPicker.SelectedItem is CodexModel model)
        {
            destination = api?.Target(model.Id) ?? $"Codex · {model.Id} · 使用当前账号额度";
            generate = (prompt, token) => api != null ? api.Client.GenerateAsync(prompt, model.Id, null, token)
                : client!.GenerateAsync(prompt, model.Id, null, token);
        }
        bool Save(int index, string summary) => Flush() &&
            CommitToolProject(review.ApplySummary(_project,index,summary), "● 已保存章节摘要");
        new ContinuityWindow(review,destination,generate,Save) { Owner = this, Icon = Icon }.ShowDialog();
        if (client is { IsConnected:false } && ReferenceEquals(client,_codex))
        {
            ConnectionStatus.Text = "● 已断开，请重新连接";
            ConnectionStatus.ToolTip = null;
            AiStatus.Text = "请重新连接";
            await DisconnectCodexAsync();
        }
    }
}

internal partial class ContinuityWindow : Window
{
    private readonly Continuity review;
    private readonly string destination;
    private readonly Func<string,CancellationToken,Task<string>>? generate;
    private readonly Func<int,string,bool> save;
    private CancellationTokenSource? pending;
    private bool closing;
    private readonly Dictionary<int,string> drafts = [];
    private int active = -1;

    internal ContinuityWindow(Continuity source, string address,
        Func<string,CancellationToken,Task<string>>? send, Func<int,string,bool> commit)
    {
        InitializeComponent();
        review = source; destination = address; generate = send; save = commit;
        Report.Text = "点击「本地检查全书」核对日期、年龄与行踪。也可选两章和提示词，再预览 AI 请求。";
        Target.ItemsSource = source.Captions;
        Reference.ItemsSource = new[] { "仅目标章" }.Concat(source.Captions).ToArray();
        Templates.ItemsSource = Continuity.Templates;
        Target.SelectionChanged += (_, _) =>
        {
            if (active >= 0) drafts[active] = Draft.Text;
            active = Target.SelectedIndex;
            if (active < 0) return;
            Reference.SelectedIndex = active > 0 ? active : review.Chapters.Length > 1 ? 2 : 0;
            Original.Text = review.Chapters[active].Summary;
            Draft.Text = drafts.GetValueOrDefault(active, "");
            Draft.IsUndoEnabled = false; Draft.IsUndoEnabled = true;
        };
        Templates.SelectionChanged += (_, _) =>
        {
            if (Templates.SelectedIndex < 0) return;
            Instruction.Text = Continuity.Templates[Templates.SelectedIndex].Instruction;
            Reference.IsEnabled = Include.IsEnabled = Templates.SelectedIndex != Continuity.SummaryTemplate;
        };
        Target.SelectedIndex = source.Start;
        Templates.SelectedIndex = 0;
        Closing += (_, e) =>
        {
            if (pending == null) return;
            closing = true; e.Cancel = true; pending.Cancel();
        };
    }

    private void DismissClick(object sender, RoutedEventArgs e)
    {
        if (pending == null) Close(); else pending.Cancel();
    }

    private async Task Run(string message, Func<CancellationToken,Task<string>> task, bool summary = false)
    {
        if (pending != null) return;
        using var token = pending = new CancellationTokenSource();
        Work.IsEnabled = false; Dismiss.Content = "停止"; Notice.Text = message;
        try
        {
            var answer = await task(token.Token);
            token.Token.ThrowIfCancellationRequested();
            if (summary && answer.Length <= 4000)
            {
                Draft.Text = answer;
                Notice.Text = "已生成候选摘要。请核对原摘要，确认后才会写入。";
            }
            else
            {
                Report.Text = answer; Report.ScrollToHome();
                Notice.Text = summary ? "结果超过 4,000 字符，请在左侧选取需要的部分。" : "请核实疑点。未更改书稿。";
            }
        }
        catch (OperationCanceledException) { Notice.Text = "已停止。"; }
        catch (Exception error) { Notice.Text = error.Message; }
        finally
        {
            pending = null; Work.IsEnabled = true; Dismiss.Content = "关闭";
            if (closing) Close();
        }
    }

    private async void ScanClick(object sender,RoutedEventArgs e) =>
        await Run("正在本地检查…", ct => Task.Run(() => review.Scan(ct),ct));

    private void ExtractClick(object sender,RoutedEventArgs e)
    {
        Draft.Text = Continuity.Extract(review.Chapters[active].Content);
        Notice.Text = "已按原文摘句。请核对、编辑候选摘要后再写入。";
    }

    private async void PreviewClick(object sender,RoutedEventArgs e)
    {
        try
        {
            var prompt = review.Prompt(active,Reference.SelectedIndex-1,Templates.SelectedIndex,Instruction.Text,Include.IsChecked==true);
            var window = new Window { Owner=this, Title="发送前核对", Width=690, Height=585, MinWidth=420, MinHeight=340,
                WindowStartupLocation=WindowStartupLocation.CenterOwner, ShowInTaskbar=false };
            var layout = new DockPanel { Margin=new Thickness(22) };
            var heading = new TextBlock { Text=destination + "\n仅发送下方内容。自定义 API 还会使用启用时填写的密钥，服务可能收费。",
                TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,12) };
            var actions = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right,
                Margin=new Thickness(0,12,0,0) };
            actions.Children.Add(new Button { Content="取消", IsCancel=true, Margin=new Thickness(0,0,8,0) });
            var send = new Button { Content="确认发送", IsEnabled=generate!=null, Style=(Style)FindResource("Primary") };
            send.Click += (_, _) => window.DialogResult = true;
            actions.Children.Add(send);
            DockPanel.SetDock(heading,Dock.Top); DockPanel.SetDock(actions,Dock.Bottom);
            layout.Children.Add(heading); layout.Children.Add(actions);
            layout.Children.Add(new TextBox { Text=prompt, IsReadOnly=true, AcceptsReturn=true, TextWrapping=TextWrapping.Wrap,
                VerticalContentAlignment=VerticalAlignment.Top, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
            window.Content = layout;
            if (window.ShowDialog()==true && generate!=null)
                await Run("正在等待模型回复…", ct=>generate(prompt,ct), Templates.SelectedIndex==Continuity.SummaryTemplate);
        }
        catch (Exception ex) { Notice.Text=ex.Message; }
    }

    private void SaveClick(object sender,RoutedEventArgs e)
    {
        var draft = Draft.Text.Trim();
        if (draft.Length==0) { Notice.Text="请先生成或填写候选摘要。"; return; }
        if (draft==Original.Text) { Notice.Text="与当前摘要相同，未重复保存。"; return; }
        if (MessageBox.Show(this,$"用候选摘要替换「{review.Chapters[active].Title}」的原摘要？章节正文保持不变。",
            "确认写入章节摘要",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try
        {
            if (save(active,draft)) DialogResult=true;
            else Notice.Text="未写入。请检查书稿保存状态。";
        }
        catch (Exception ex) { Notice.Text=ex.Message; }
    }
}
