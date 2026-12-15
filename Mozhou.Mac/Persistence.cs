using Avalonia.Controls;
using Avalonia.Threading;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private bool _dirty, _allowClose, _transition;
    private long _revision;
    private readonly DispatcherTimer _timer = new() { Interval=TimeSpan.FromMilliseconds(750) };
    private Task<bool>? _write;
    private void WireAutosave()
    {
        _draftClock.Tick+=PreserveDraft;
        _timer.Tick+=async (_,_) =>
        {
            _timer.Stop();
            if (_transition || !InBook || !_dirty || _closing) return;
            await FlushAsync();
        };
    }
    private void Changed()
    {
        if(!InBook) return;
        _revision++; _dirty=true;
        _timer.Stop(); _timer.Start();
        if (!_draftClock.IsEnabled) _draftClock.Start();
        Status("有修改，等待保存…");
        UpdateStats(false);
    }
    private bool CanSwitch()
    {
        if(!AiBusy) return true;
        Status("请先停止写作搭档，等待当前操作结束。"); return false;
    }
    private async Task WaitForWriter()
    {
        while (_write is { } task)
        {
            await task;
            if(ReferenceEquals(_write,task)) _write=null;
        }
    }
    private async Task<bool> WriteDraft()
    {
        try
        {
            var store=_store; var book=_project; var revision=_revision;
            var copy=book.CreateSaveSnapshot(); var words=PendingWords();
            Status("正在保存…");
            await Task.Run(()=>store.SaveSnapshot(copy,book));
            SaveWritingProgress(words);
            book.FormatVersion=Math.Max(book.FormatVersion,copy.FormatVersion);
            if(revision==_revision)
            {
                book.UpdatedAt=copy.UpdatedAt; _dirty=false;
                ProtectedSave();
                Populate(_entry?.Id,true); UpdateStats();
            }
            return true;
        }
        catch(Exception e)
        {
            if (InBook && _dirty && _store.Protection is { } guard) _ = guard.CheckpointAsync(_project);
            Status("保存失败，请先另存副本或导出正文。"+e.Message);
            return false;
        }
    }
    private async Task<bool> FlushAsync()
    {
        _timer.Stop();
        if(!InBook) return true;
        var owner=_store;
        while (_dirty || _write!=null)
        {
            var task=_write??=WriteDraft();
            bool ok=await task;
            if(ReferenceEquals(task,_write)) _write=null;
            if(!ok || !ReferenceEquals(owner,_store)) return false;
        }
        if(_pendingWords.Count!=0 || _statsWarning!=null) SaveWritingProgress(PendingWords());
        return await FlushChat();
    }
    private async Task ManualSave()
    {
        if (!await FlushAsync()) await Message(this, _status.Text??"保存未完成。");
        else { ProtectedSave(); UpdateStats(); }
    }
    private async Task<bool> CommitToolProject(NovelProject candidate,string status)
    {
        if (!InBook || candidate.Id!=_project.Id || _dirty || AiBusy || _transition) return false;
        _transition=true; _body.IsEnabled=false;
        try
        {
            await WaitForWriter();
            if(_dirty || AiBusy) return false;
            try { await Task.Run(()=>_store.Save(candidate)); }
            catch(Exception ex) { Status("未能保存更改。"+ex.Message); return false; }
            _project=candidate;
            _revision++;
            RefreshBook(); Status(status); return true;
        }
        finally { _transition=false; _body.IsEnabled=true; }
    }
    private async Task<bool> SafeToLeave()
    {
        if(!CanSwitch()) return false;
        if(await FlushAsync()) return CanSwitch();
        await Message(this, (_status.Text??"保存未完成。")+"\n当前窗口内的修改仍保留。可从「项目」另存副本。");
        return false;
    }

    private async void ClosingBook(object? sender, WindowClosingEventArgs e)
    {
        if(_allowClose || _closed) return;
        e.Cancel=true;
        if (_closing || _running || _transition || !IsEnabled) return;
        _closing=true; _body.IsEnabled=false;
        try
        {
            if(AiBusy)
            {
                StopAssistant();
                for(int i=0; AiBusy && i<100; i++) await Task.Delay(50);
                if(AiBusy) { Status("正在停止写作搭档，请稍后关闭。"); return; }
            }
            if (!await FlushAsync())
            {
                if(!await Confirm(this,(_status.Text??"保存失败。")+"\n仍要放弃未保存的修改并关闭吗？")) return;
            }
            else if(InBook) Remember();
            _allowClose=true;
            Dispatcher.UIThread.Post(Close);
        }
        catch(Exception ex){await Message(this,ex.Message);}
        finally { if(!_allowClose){_body.IsEnabled=true; _closing=false;} }
    }
    private void Remember()
    {
        try { _shelf.Remember(_store.Location,_project); }
        catch(Exception e) { Status("书架未更新。"+e.Message); }
    }
    private void Detach()
    {
        _draftClock.Stop();
        _timer.Stop();
        if(!InBook) return;
        EndDesk();
        ClearReferencePane(); ResetAssistant(); ResetTools();
        var old=_store;
        _store=null!; _project=new(); _dirty=false;
        _populating=true;
        try{_entries.ItemsSource=null;_filter.Text="";} finally{_populating=false;}
        Display(null);
        _bookTitle.Text=""; ToolTip.SetTip(_bookTitle,null);
        old.Dispose();
    }
    private void Attach(ProjectStore store, NovelProject project)
    {
        _shelfRead?.Cancel();
        Detach();
        _store=store; _project=project; _section="chapter"; _revision=0;
        _chapters=new ChapterDesk(DataRoot,store.Location,project);
        _focus=_chatVisible=_meta.IsExpanded=false;
        _library.IsVisible=false; _workspace.IsVisible=true;
        OpenWritingLedger(); RefreshBook(); LoadAssistant(); Status("已打开本地书稿");
        OfferRecovery(store);
        Remember();
    }
    private async Task BackToShelf()
    {
        if (!InBook || !await SafeToLeave()) return;
        Remember(); Detach(); Title="墨舟"; _library.IsVisible=true; _workspace.IsVisible=false;
        await RefreshLibrary();
    }
    private async Task OpenPath(string path,bool copied=false)
    {
        if(!copied && !await SafeToLeave()) return;
        var location=Path.GetFullPath(path);
        if (Path.GetFileName(location).Equals("project.mozhou.json",StringComparison.OrdinalIgnoreCase))
            location=Path.GetDirectoryName(location)!;
        if(!Directory.Exists(location) && !location.EndsWith(".mozhou",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .mozhou 文档或旧书稿的 project.mozhou.json。");
        var next=new ProjectStore(location);
        bool wasEnabled=_body.IsEnabled; _body.IsEnabled=false;
        try
        {
            NovelProject project;
            try { project=await Task.Run(next.Load); }
            catch(Exception ex) when (ex is InvalidDataException or FileNotFoundException or System.Text.Json.JsonException)
            {
                bool previous=next.IsDocument ? File.Exists(location) &&
                    new SingleFileDocument(location).ReadFile("project.mozhou.json.bak")!=null : File.Exists(next.FilePath+".bak");
                if(!previous) throw;
                if(!await Confirm(this,"主稿无法读取。尝试恢复上一次保存的备份？\n"+ex.Message))return;
                project=await Task.Run(next.RestorePrevious);
            }
            Attach(next,project);
        }
        finally { if(_store!=next) next.Dispose(); _body.IsEnabled=wasEnabled; }
    }
    private async Task Restore(bool history)
    {
        if (!await SafeToLeave()) return;
        string? name=null;
        if(history)
        {
            var files=_store.ListHistory();
            if(files.Count==0){await Message(this,"还没有历史版本。");return;}
            var list=new ListBox { ItemsSource=files.Select((n,i)=>$"{i+1:D2}    {ComparisonTool.HistoryLabel(n)}").ToArray(), SelectedIndex=0 };
            var win=Dialog("选择要恢复的版本",500,490);
            var actions=Row(Button("取消",()=>win.Close()), Primary(Button("选择",()=>win.Close(list.SelectedIndex))));
            win.Content=Layout("*,12,Auto","*",(list,0,0),(actions,2,0));
            if(await win.ShowDialog<int?>(this) is not int i || i<0) return;
            name=files[i];
        }
        if(!await Confirm(this,"恢复"+(name==null?"上次保存的内容":ComparisonTool.HistoryLabel(name))+"？\n当前书稿会保留在历史中。聊天记录不回退。")) return;
        if(!await SafeToLeave())return;
        _body.IsEnabled=false;
        try
        {
            if(await Task.Run(()=>_store.RestoreIfChanged(name)) is not {} restored){Status("版本与当前稿相同，已保留编辑状态。");return;}
            _project=restored; _revision++;
            _replacementUndo=null;
            RefreshBook(); Status("已恢复书稿。聊天记录保持不变。");
        }
        finally{_body.IsEnabled=true;}
    }
}
