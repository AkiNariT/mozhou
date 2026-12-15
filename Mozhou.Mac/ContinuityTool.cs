using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private Task OpenContinuity() => PreparedTool(async () =>
    {
        var review = new Continuity(_project, _entry?.Id);
        if (review.Chapters.Length == 0)
        {
            await Ui.Message(this,"请先新建章节。");
            return;
        }
        var client = _aiCodex;
        Func<string,CancellationToken,Task<string>>? generate = null;
        string destination = "未连接服务。请先在写作搭档中启用模型。";
        if ((_aiApi != null || client?.IsConnected == true) && AiModel is { } model)
        {
            destination = _aiApi == null ? $"Codex · {model.Id} · 使用当前账号额度"
                : $"{_aiApi.Profile.Name} · {model.Id}\n{_aiApi.Client.Endpoint.AbsoluteUri}";
            generate = (prompt, token) => GenerateAi(prompt,model.Id,null,token);
        }
        Task Save(int index,string summary) =>
            ApplyToolChanges(review.ApplySummary(_project,index,summary),"已保存章节摘要");
        await new ContinuityTool(review,destination,generate,Save).ShowDialog<bool>(this);
        if (client is { IsConnected:false } && ReferenceEquals(client,_aiCodex))
        {
            _aiCodex = null;
            SetAiModels([],null);
            _aiStatus.Text = "已断开，请重新连接";
            UpdateAiControls();
            await client.DisposeAsync();
        }
    });
}

internal sealed class ContinuityTool : ToolWindow
{
    private readonly Continuity review;
    private readonly Func<string,CancellationToken,Task<string>>? generate;
    private readonly Func<int,string,Task> save;
    private readonly string destination;
    private readonly ComboBox target, reference, templates;
    private readonly CheckBox include = new() { Content="附带人设、时间线与伏笔" };
    private readonly TextBox instruction = Field(), report = Field(true), original = Field(true), draft = Field();
    private readonly Control body;
    private readonly Button dismiss;
    private CancellationTokenSource? pending;
    private bool closing;
    private readonly Dictionary<int,string> drafts = [];
    private int active = -1;
    private static TextBox Field(bool readOnly = false) => new()
    {
        AcceptsReturn=true, TextWrapping=TextWrapping.Wrap, VerticalContentAlignment=VerticalAlignment.Top,
        IsReadOnly=readOnly, IsUndoEnabled=!readOnly
    };

    internal ContinuityTool(Continuity source, string address,
        Func<string,CancellationToken,Task<string>>? send, Func<int,string,Task> commit)
        : base("剧情核对与摘要",960,730)
    {
        review = source; destination = address; generate = send; save = commit;
        target = Options(source.Captions);
        reference = Options(["仅目标章", .. source.Captions]);
        templates = Options(Continuity.Templates.Select(t=>t.Title).ToArray());
        report.Text = "点击「本地检查全书」核对日期、年龄与行踪。也可选两章和提示词，再预览 AI 请求。";
        instruction.MaxLength = 1800; instruction.Height = 76;
        draft.MaxLength = 4000; original.Height = 54;
        var buttons = Ui.Row(Act("本地检查全书",async ()=>await ScanBook()),
            Act("本地提取摘要",Extract),Act("预览 AI 请求…",async ()=>await Preview()),
            Submit("写入候选摘要…",Save,true));
        body = Rows("Auto,Auto,Auto,Auto,*,Auto",
            Label("本地检查只提示明确公历日期、已建档人物的年龄与同一时刻的地点，以及剧情关联。倒叙、同名与地名差异需人工核实。AI 仅分析预览中的节选。",13),
            Columns("*,*",Rows("Auto,Auto", Label("目标章节"),target),Rows("Auto,Auto",Label("对照章节"),reference)),
            Columns("190,*,Auto", templates,include,Label("提示词可编辑",13)),
            instruction,
            Columns("3*,2*",Rows("Auto,*", Label("核对结果 · 只读"),report),
                Rows("Auto,Auto,Auto,*",Label("原摘要"),original,Label("候选摘要 · 可编辑，确认后写入"),draft)),
            buttons);
        dismiss = Act("关闭", () => { if (pending == null) Close(); else pending.Cancel(); });
        LayoutBody(body,dismiss);
        Status.Text = "本地检查与摘句无需联网。发送前请核对模型、服务地址和正文范围。";
        target.SelectedIndex = source.Start;
        SelectTarget();
        SelectTemplate();
        target.SelectionChanged += (_,_)=>SelectTarget();
        templates.SelectionChanged += (_,_)=>SelectTemplate();
        Closing += (_,e) =>
        {
            if (pending == null) return;
            e.Cancel=true; closing=true; pending.Cancel();
        };
    }

    private void SelectTarget()
    {
        if (active >= 0) drafts[active] = draft.Text ?? "";
        active = target.SelectedIndex;
        if (active < 0) return;
        reference.SelectedIndex = active > 0 ? active : review.Chapters.Length > 1 ? 2 : 0;
        original.Text = review.Chapters[active].Summary;
        draft.IsUndoEnabled=false;
        draft.Text=drafts.GetValueOrDefault(active,"");
        draft.IsUndoEnabled=true;
    }

    private void SelectTemplate()
    {
        if (templates.SelectedIndex < 0) return;
        instruction.Text = Continuity.Templates[templates.SelectedIndex].Instruction;
        reference.IsEnabled = include.IsEnabled = templates.SelectedIndex != Continuity.SummaryTemplate;
    }

    private async Task Run(string message, Func<CancellationToken,Task<string>> task, bool summary=false)
    {
        if (pending != null) return;
        using var token = pending = new CancellationTokenSource();
        body.IsEnabled = false; dismiss.Content = "停止"; Status.Text = message;
        try
        {
            var answer = await task(token.Token);
            token.Token.ThrowIfCancellationRequested();
            if (summary && answer.Length <= 4000)
            {
                draft.Text = answer;
                Status.Text = "已生成候选摘要。请核对原摘要，确认后才会写入。";
            }
            else
            {
                report.Text = answer; report.CaretIndex = 0;
                Status.Text = summary ? "结果超过 4,000 字符，请在左侧选取需要的部分。" : "请核实疑点。未更改书稿。";
            }
        }
        catch (OperationCanceledException) { Status.Text = "已停止。"; }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            pending = null; body.IsEnabled = true; dismiss.Content = "关闭";
            if (closing) Close();
        }
    }

    internal Task ScanBook() => Run("正在本地检查…", ct => Task.Run(()=>review.Scan(ct),ct));

    private void Extract()
    {
        draft.Text = Continuity.Extract(review.Chapters[active].Content);
        Status.Text = "已按原文摘句。请核对、编辑候选摘要后再写入。";
    }

    private async Task Preview()
    {
        try
        {
            var prompt = review.Prompt(active,reference.SelectedIndex-1,templates.SelectedIndex,
                instruction.Text ?? "",include.IsChecked==true);
            var win = Ui.Dialog("发送前核对",690,585);
            var send = Act("确认发送",()=>win.Close(true),true);
            send.IsEnabled = generate != null;
            var preview = Field(true); preview.Text = prompt;
            win.Content = Rows("Auto,*,Auto",Label(destination +
                "\n仅发送下方内容。自定义 API 还会使用启用时填写的密钥，服务可能收费。"),preview,
                Columns("*,Auto,Auto",new Border(),Act("取消",()=>win.Close(false)),send));
            if (await win.ShowDialog<bool>(this) && generate != null)
                await Run("正在等待模型回复…",ct=>generate(prompt,ct),templates.SelectedIndex==Continuity.SummaryTemplate);
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async Task Save()
    {
        string text = draft.Text?.Trim() ?? "";
        if (text.Length==0) { Status.Text="请先生成或填写候选摘要。"; return; }
        if (text==original.Text) { Status.Text="与当前摘要相同，未重复保存。"; return; }
        if (!await ConfirmAsync("确认写入章节摘要",
            $"用候选摘要替换「{review.Chapters[active].Title}」的原摘要？章节正文保持不变。","确认写入")) return;
        await save(active,text);
        Finish();
    }
}
