using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Mozhou.Core;
using System.Diagnostics;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private readonly TextBox _findBook=new() { Watermark="按书名或简介搜索", MaxWidth=380, HorizontalAlignment=HorizontalAlignment.Stretch };
    private readonly TextBlock _shelfNotice=Label("",13), _bookCount=Label("",14,true);
    private readonly ListBox _books=new() { Background=Brushes.Transparent, BorderThickness=new(0) };
    private readonly TextBlock _blank=Label("还没有作品。新建一本小说，或打开已有的 .mozhou 文件。",16);
    private IReadOnlyList<ShelfBook> _allBooks=[];
    private CancellationTokenSource? _shelfRead;

    private Control BuildLibrary()
    {
        using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("Logo.png")!;
        var brand=Row(new Image{Source=new Bitmap(stream),Width=48,Height=48},Label("墨舟",26,true));
        var caps=Row(Command("本机草稿与备份",ShowProtection),Command("使用说明",Help),Command("外观与排版",Appearance),Command("版本与更新",Updates));
        var header=Layout("*","*,Auto",(brand,0,0),(caps,0,1));
        var actions=Row(Command("导入 Word / EPUB",ImportBook),Command("打开小说",PickOpen),Primary(Command("＋  新建小说",NewBook)));
        var title=Layout("*","*,Auto",(Label("我的书架",30,true),0,0),(actions,0,1));
        var browse=Layout("*","*,320",(_bookCount,0,0),(_findBook,0,1));
        _findBook.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)FilterShelf();};
        _books.ItemTemplate=new FuncDataTemplate<ShelfBook>((book,_)=>
        {
            if(book==null) return null;
            var initials=new TextBlock{Text="卷",FontSize=20,FontWeight=FontWeight.SemiBold,Foreground=Brushes.White,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var stamp=new Border { Width=48,Height=62,CornerRadius=new(3,6,6,3),Child=initials,Background=book.IsAvailable?Green:Red };
            var details=Column(Label(book.Title,18,true),Label(book.IsAvailable?
                $"{book.ChapterCount} 章   ·   {book.WordCount:N0} 字   ·   {book.UpdatedAt.ToLocalTime():yyyy/MM/dd HH:mm}":"文件暂不可用，请重新定位",12),
                Label(string.IsNullOrWhiteSpace(book.Description)?book.Folder:book.Description,13));
            details.Spacing=4; details.Children[1].Opacity=.78; details.Children[2].Opacity=.68;
            var buttons=Row(Command("移出",()=>Forget(book)),Command("重新定位",()=>Locate(book)),Command("打开",()=>OpenPath(book.Folder)));
            var row=Layout("*","Auto,*,Auto",(stamp,0,0),(details,0,1),(buttons,0,2));
            row.Margin=new(8,12); row.ColumnSpacing=18;
            ToolTip.SetTip(details,book.Folder);
            return row;
        });
        _books.DoubleTapped+=(_,e)=>
        {
            if(_books.SelectedItem is ShelfBook book && e.Source is Visual v &&
                v.FindAncestorOfType<Avalonia.Controls.Button>(true)==null) Run(()=>OpenPath(book.Folder));
        };
        _blank.HorizontalAlignment=HorizontalAlignment.Center; _blank.Opacity=.65;
        var catalog=new Grid { Children={_books,_blank} };
        var foot=Layout("*","*,Auto",(_shelfNotice,0,0),(Command("刷新书架",RefreshLibrary),0,1));
        var page=Layout("Auto,36,Auto,26,Auto,12,*,12,Auto","*",
            (header,0,0),(title,2,0),(browse,4,0),(catalog,6,0),(foot,8,0));
        page.Margin=new(56,32,56,22);page.MaxWidth=1100;
        return page;
    }

    private void FilterShelf()
    {
        var search=(_findBook.Text??"").Trim();
        var matches=_allBooks.Where(b=>b.Title.Contains(search,StringComparison.OrdinalIgnoreCase)
            || b.Description.Contains(search,StringComparison.OrdinalIgnoreCase)).ToList();
        _books.ItemsSource=matches;
        _bookCount.Text=$"最近打开     {matches.Count} 部作品";
        _blank.IsVisible=matches.Count==0;
        _blank.Text=search.Length==0?"还没有作品。新建一本小说，或打开已有的 .mozhou 文件。":"没有匹配的作品";
    }
    private async Task RefreshLibrary()
    {
        _shelfRead?.Cancel();
        using var current=new CancellationTokenSource();
        _shelfRead=current;
        try
        {
            var books=await Task.Run(()=>_shelf.Refresh(current.Token));
            if(InBook || current.IsCancellationRequested)return;
            _allBooks=books; FilterShelf();
            _shelfNotice.Text="书稿保存在你选择的位置，移出书架不会删除文件。";
        }
        catch(OperationCanceledException) when(current.IsCancellationRequested){}
        catch(Exception ex){ if(!current.IsCancellationRequested) _shelfNotice.Text=ex.Message; }
        finally { if(_shelfRead==current) _shelfRead=null; }
    }
    private async Task Forget(ShelfBook book)
    {
        if(!await Confirm(this,"从书架移出「"+book.Title+"」？磁盘上的书稿会保留。")) return;
        _shelf.Forget(book.Folder); await RefreshLibrary();
    }
    private async Task Locate(ShelfBook book)
    {
        if(await PickInput(false) is not {} path) return;
        var target=Path.GetFileName(path).Equals("project.mozhou.json",StringComparison.OrdinalIgnoreCase)
            ?Path.GetDirectoryName(path)!:path;
        using var store=new ProjectStore(target);
        var project=await Task.Run(store.Load);
        if(!await Confirm(this,$"将「{book.Title}」的书架入口改为「{project.Title}」？\n{target}"))return;
        _shelf.Remember(store.Location,project);
        if(!string.Equals(store.Location,book.Folder,StringComparison.Ordinal)) _shelf.Forget(book.Folder);
        await RefreshLibrary();
    }
    private static FilePickerFileType FileTypes(string name,params string[] patterns) =>
        new(name){ Patterns=patterns, AppleUniformTypeIdentifiers=["public.data"] };
    private async Task<string?> PickInput(bool exchange)
    {
        var files=await StorageProvider.OpenFilePickerAsync(new()
        {
            Title=exchange?"导入 Word 或 EPUB":"打开 .mozhou 或旧版 project.mozhou.json",
            AllowMultiple=false,
            FileTypeFilter=[exchange?FileTypes("Word / EPUB","*.docx","*.epub"):
                FileTypes("墨舟小说","*.mozhou","project.mozhou.json")]
        });
        if(files.Count==0)return null;
        using var file=files[0];
        var path=file.TryGetLocalPath()??throw new IOException("请先将文件下载到本机。");
        if(!exchange && !path.EndsWith(".mozhou",StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(path).Equals("project.mozhou.json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择墨舟文档或旧目录中的 project.mozhou.json。");
        return path;
    }
    private async Task<string?> Destination(string caption,string title,string ext,bool create=false)
    {
        string name=string.Concat(title.Select(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c)?'_' :c)).Trim().TrimEnd('.');
        using var file=await StorageProvider.SaveFilePickerAsync(new()
        {
            Title=caption, SuggestedFileName=(name.Length==0?"墨舟小说":name)+"."+ext, DefaultExtension=ext,
            FileTypeChoices=[FileTypes(ext.ToUpperInvariant(),"*."+ext)], ShowOverwritePrompt=true
        });
        if(file==null)return null;
        var path=file.TryGetLocalPath()??throw new IOException("请选择本机可写目录。");
        if(Path.GetExtension(path).Length==0) path+="."+ext;
        if(!path.EndsWith("."+ext,StringComparison.OrdinalIgnoreCase))throw new IOException("请使用 ."+ext+" 扩展名。");
        if(Directory.Exists(path) || (create && File.Exists(path)))throw new IOException("目标已存在。请使用新的文件名，避免覆盖原件。");
        if(File.Exists(path) && !await Confirm(this,"将替换现有文件，是否继续？\n"+path))return null;
        return path;
    }
    private async Task PickOpen()
    {
        if(CanSwitch() && await PickInput(false) is {} path) await OpenPath(path);
    }
    private async Task CreateBook(NovelProject book)
    {
        var path=await Destination("新建墨舟小说",book.Title,"mozhou",true);
        if(path==null || !await SafeToLeave())return;
        BookExchange.CreateDocument(book,path,InBook?_store:null);
        await OpenPath(path);
    }
    private async Task NewBook()
    {
        if(CanSwitch() && await Prompt(this,"新建小说","我的新小说") is {} title)
            await CreateBook(ProjectContent.CreateEmpty(title));
    }
    private async Task ImportBook()
    {
        if(!CanSwitch() || await PickInput(true) is not {} path)return;
        var draft=await Task.Run(()=>BookExchange.Import(path));
        var win=Dialog("导入预览",640,500);
        var title=new TextBox{Text=draft.Title,Watermark="书名"};
        var list=new ListBox{ItemsSource=draft.Entries.Select(e=>$"{e.Group}　{e.Title}　·　{ProjectContent.CountWords(e.Content):N0} 字").ToArray()};
        var actions=Row(Button("取消",()=>win.Close(false)),Primary(Button("另存为新书稿…",()=>win.Close(true))));
        var page=Layout("Auto,Auto,*,Auto","*",(Label($"导入 {draft.Entries.Count} 章正文，复杂排版和插图不会保留。"),0,0),
            (title,1,0),(list,2,0),(actions,3,0)); page.RowSpacing=12;
        win.Content=page;
        if(!await win.ShowDialog<bool>(this))return;
        if(string.IsNullOrWhiteSpace(title.Text))throw new InvalidDataException("请填写书名。");
        draft.Title=title.Text.Trim();
        await CreateBook(draft);
    }
    private async Task Rename()
    {
        if(await Prompt(this,"修改书名",_project.Title) is not {} title || string.IsNullOrWhiteSpace(title))return;
        if(await Prompt(this,"小说简介",_project.Description) is not {} desc)return;
        _project.Title=title.Trim(); _project.Description=desc;
        RefreshBook();Changed();await FlushAsync();
    }
    private Task RevealFile()
    {
        if(OperatingSystem.IsMacOS())
            Process.Start(new ProcessStartInfo("/usr/bin/open"){ UseShellExecute=false,ArgumentList={"-R",_store.Location} });
        else Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_store.FilePath)!){UseShellExecute=true});
        return Task.CompletedTask;
    }
    private async Task SaveAs()
    {
        if(!CanSwitch() || await Destination("另存完整书稿",_project.Title+"-副本","mozhou",true) is not {} path)return;
        if(!CanSwitch())return;
        _body.IsEnabled=false; _timer.Stop();
        try
        {
            await WaitForWriter();
            var chat=ChatOverride();
            var original=_store.IsDocument?null:_store.Location;
            await Task.Run(()=>_store.SaveDocumentCopy(path,_project,chat));
            await OpenPath(path,true);
            if(_store.Location==path)
            {
                Status("已切换到副本，原稿保留。");
                if(original!=null)_shelf.Forget(original);
            }
        }
        finally{_body.IsEnabled=true;if(_dirty)_timer.Start();}
    }
    private async Task Export(string ext)
    {
        bool typeset=false;
        if(ext!="zip")
        {
            var snapshot=_project.CreateSaveSnapshot();
            var scan=await Task.Run(()=>PublicationReview.Scan(snapshot));
            var review=Dialog("导出前检查",590,295);
            var actions=Row(Button("取消",()=>review.Close()),Button("统一排版",()=>review.Close(true)),
                Primary(Button("保留原样",()=>review.Close(false))));
            review.Content=Layout("*,12,Auto","*",(new ScrollViewer { Content=new TextBlock
                {TextWrapping=TextWrapping.Wrap,LineHeight=24,Text=scan.Report} },0,0),(actions,2,0));
            if(await review.ShowDialog<bool?>(this) is not bool answer)return;
            typeset=answer;
        }
        var path=await Destination("导出 "+ext.ToUpperInvariant(),_project.Title+(ext=="zip"?DateTime.Now.ToString("-yyyyMMdd-HHmm"):""),ext);
        if(path==null)return;
        _body.IsEnabled=false;
        try
        {
            if(!await FlushAsync() && ext=="zip") return;
            await Task.Run(()=>
            {
                if(ext=="zip") _store.CreateBackup(path);
                else _store.ExportReviewed(path,ext,typeset,true);
            });
            Status("已导出到 "+path);
        }
        finally{_body.IsEnabled=true;}
    }
}
