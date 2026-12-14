using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private void CompareChaptersClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        try
        {
            var view = new ChapterComparisonWindow(_store, _project, _selected?.Id) { Icon=Icon, Owner=this };
            view.ShowDialog();
        }
        catch(Exception error) { ShowError("无法读取章节历史",error); }
    }
}

public partial class ChapterComparisonWindow : Window
{
    private readonly ProjectStore store;
    private readonly IReadOnlyList<ChapterText> current;
    private readonly IReadOnlyList<string> names;
    private string? preferred;
    private CancellationTokenSource? job;
    private readonly SemaphoreSlim previewReader = new(1,1);
    private bool binding;
    private List<ChapterLine> rows=[];
    private ChapterPair? pair;

    internal ChapterComparisonWindow(ProjectStore store, NovelProject project, string? selected)
    {
        InitializeComponent();
        this.store=store;
        current=ChapterReview.Capture(project);
        names=store.ListHistory();
        preferred=selected;
        var labels=new[]{"当前稿"}.Concat(names.Select((name,i)=>$"{i+1:00}　{Dialogs.HistoryLabel(name)}")).ToArray();
        FromVersion.ItemsSource=labels; ToVersion.ItemsSource=labels.ToArray();
        FromVersion.SelectedIndex=names.Count>0 ? 1 : 0;
        ToVersion.SelectedIndex=0;
        Loaded+=async (_,_)=>await ReloadAsync();
        Closed+=(_,_)=>job?.Cancel();
        FromVersion.SelectionChanged+=VersionChanged;
        ToVersion.SelectionChanged+=VersionChanged;
        Chapter.SelectionChanged+=async (_,_)=>
        {
            if(binding || Chapter.SelectedItem is not ChapterPair selectedPair) return;
            preferred=selectedPair.Id;
            await ReloadAsync(selectedPair);
        };
    }

    private async void VersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!binding) await ReloadAsync();
    }

    private async void SwapClick(object sender, RoutedEventArgs e)
    {
        binding=true;
        try { (FromVersion.SelectedIndex,ToVersion.SelectedIndex)=(ToVersion.SelectedIndex,FromVersion.SelectedIndex); }
        finally { binding=false; }
        await ReloadAsync();
    }

    private void ClearDisplay(string message)
    {
        Summary.Text=""; Empty.Text=message; Rows.ItemsSource=null; pair=null; rows=[];
        Next.IsEnabled=Previous.IsEnabled=CopyLeft.IsEnabled=CopyRight.IsEnabled=OnlyChanges.IsEnabled=false;
    }

    internal async Task ReloadAsync(ChapterPair? chosen=null)
    {
        job?.Cancel();
        int left=FromVersion.SelectedIndex,right=ToVersion.SelectedIndex;
        string? selected=preferred;
        ClearDisplay("正在比对章节…");
        if (chosen==null)
        {
            binding=true;
            try { Chapter.ItemsSource=null; }
            finally { binding=false; }
        }
        if(left<0 || right<0) return;
        using var request=new CancellationTokenSource(); job=request;
        var token=request.Token;
        List<ChapterPair>? pairs=null;
        List<ChapterLine> lines=[];
        string? failure=null;
        try
        {
            await Task.Run(()=>
            {
                if(chosen==null)
                {
                    IReadOnlyList<ChapterText> Get(int index)
                    {
                        token.ThrowIfCancellationRequested();
                        if(index==0) return current;
                        // Rapid switching must never unpack several full manuscripts at once.
                        previewReader.Wait(token);
                        try { return store.ReadChapterHistory(names[index-1]); }
                        finally { previewReader.Release(); }
                    }
                    var from=Get(left);
                    var to=left==right ? from : Get(right);
                    token.ThrowIfCancellationRequested();
                    pairs=ChapterReview.Pair(from,to);
                    chosen=pairs.FirstOrDefault(x=>x.Id==selected) ?? pairs.FirstOrDefault(x=>x.State!="相同") ?? pairs.FirstOrDefault();
                }
                if (chosen!=null) lines=ChapterReview.Compare(chosen,token);
            },token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex) { failure=ex.Message; }
        await Dispatcher.InvokeAsync(()=>
        {
            if (job!=request) return;
            job=null;
            if(token.IsCancellationRequested) return;
            if(failure!=null) { ClearDisplay("无法比较此版本，请选择其他归档。\n"+failure); return; }
            if(chosen==null) { ClearDisplay("两份书稿均没有章节。"); return; }
            if(pairs!=null)
            {
                binding=true;
                try { Chapter.ItemsSource=pairs; Chapter.SelectedItem=chosen; }
                finally { binding=false; }
            }
            pair=chosen; preferred=chosen.Id; rows=lines;
            DisplayRows();
        });
    }

    internal void DisplayRows()
    {
        if(pair==null) return;
        var changed=rows.Where(x=>x.Changed).ToList();
        var shown=OnlyChanges.IsChecked==true ? changed : rows;
        Rows.ItemsSource=shown;
        if(shown.Count>0) Rows.ScrollIntoView(shown[0]);
        Previous.IsEnabled=Next.IsEnabled=changed.Count>0;
        CopyLeft.IsEnabled=pair.Left!=null;
        CopyRight.IsEnabled=pair.Right!=null;
        OnlyChanges.IsEnabled=true;
        Empty.Text=shown.Count==0 ? "两个版本相同" : "";
        Summary.Text=names.Count==0 ? "暂无归档。再次保存后可与当前稿对比。" :
            changed.Count==0 ? "两个版本的章节内容相同" :
            $"{pair.State} · {changed.Count:N0} 处差异　左侧红色为原文，右侧绿色为改文";
    }
    private void OnlyChangesClick(object sender, RoutedEventArgs e) => DisplayRows();
    private void PreviousClick(object sender, RoutedEventArgs e) => Step(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Step(1);
    private void Step(int delta)
    {
        int at=Rows.SelectedIndex, count=Rows.Items.Count;
        if(at<0 && delta<0) at=0;
        for(int i=0;i<count;i++)
        {
            at=(at+delta+count)%count;
            if(Rows.Items[at] is not ChapterLine {Changed:true} line) continue;
            Rows.SelectedIndex=at;Rows.ScrollIntoView(line);return;
        }
    }
    private void CopyClick(object sender,RoutedEventArgs e)
    {
        var version=sender==CopyLeft ? pair?.Left : pair?.Right;
        if(version==null) return;
        try
        {
            if(version.Content.Length==0) {Summary.Text="此版章节正文为空。";return;}
            Clipboard.SetText(version.Content);
            Summary.Text=$"已复制「{version.Title}」的章节正文";
        }
        catch(Exception ex){ Summary.Text="复制失败，"+ex.Message; }
    }
}
