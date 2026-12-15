using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mozhou.Core;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string,string> Sections = new()
    {
        ["chapter"]="正文写作", ["character"]="人设档案", ["outline"]="故事大纲",
        ["world"]="世界观设定", ["note"]="灵感笔记", ["memory"]="长期记忆"
    };
    private NovelProject _project = new();
    private ProjectStore _store = null!;
    private bool InBook => _store is not null;
    private NovelEntry? _entry;
    private readonly ManuscriptStatistics _statistics = new();
    private string DataRoot { get; }
    private readonly BookshelfStore _shelf;
    private readonly Grid _body = new();
    private readonly TextBlock _status = Label("",12);
    private readonly TextBlock _counts = Label("",12);
    private readonly TextBlock _reminder = Label("",13);
    private readonly TextBlock _heading = Label("",17,true);
    private readonly TextBlock _bookTitle = Label("",16,true);
    private readonly Button _goal, _zen, _chatToggle;
    private readonly Control _library, _workspace, _navigation, _assistant, _gallery, _top;
    private readonly Grid _desk;
    private readonly TextBox _filter = new() { Watermark="在当前分类中搜索…" };
    private readonly ListBox _entries = new() { Background=Brushes.Transparent, BorderThickness=new(0) };
    private readonly TextBox _title = new() { Watermark="条目名称", FontSize=22, FontWeight=FontWeight.SemiBold,
        BorderThickness=new(0), Background=Brushes.Transparent, Padding=new(0,5) };
    private readonly TextBox _group = new() { Watermark="分卷或分类" };
    private readonly TextBox _tags = new() { Watermark="标签" };
    private readonly TextBox _summary = new() { Watermark="摘要", AcceptsReturn=true, TextWrapping=TextWrapping.Wrap, MaxHeight=90 };
    private readonly TextBox _editor = new() { Name="ContentBox", AcceptsReturn=true, AcceptsTab=true,
        TextWrapping=TextWrapping.Wrap, BorderThickness=new(0), Padding=new(0,12,8,24),
        Background=Brushes.Transparent, Watermark="从这里开始写作…", VerticalContentAlignment=VerticalAlignment.Top };
    private readonly Expander _meta = new() { Header="分卷、标签与摘要", HorizontalAlignment=HorizontalAlignment.Stretch,
        HorizontalContentAlignment=HorizontalAlignment.Stretch };
    private readonly Border _sheet = new() { Padding=new(28,16,24,0), MaxWidth=960 };
    private readonly Dictionary<string,Button> _sectionButtons = new();
    private readonly Border _rail = new();
    private readonly Border _empty = new();
    private string _section="chapter";
    private bool _populating, _running, _focus, _chatVisible, _closing, _closed;
    private string? _queuedFile;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData), "Mozhou", "UserData")) { }

    internal MainWindow(string root)
    {
        DataRoot = root;
        _shelf = new BookshelfStore(root);
        Width=1280; Height=840; MinWidth=970; MinHeight=650;
        Title="墨舟"; WindowStartupLocation=WindowStartupLocation.CenterScreen;
        using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("Logo.png")!)
            Icon = new WindowIcon(stream);
        _library=BuildLibrary();
        _navigation=BuildNavigation();
        _assistant=BuildAssistant();
        _gallery=BuildGallery();
        _goal=Button("今日净增", () => Run(OpenGoals));
        _zen=Button("专注", ToggleFocus);
        _chatToggle=Button("写作搭档", () => { _referenceOpen=false; _chatVisible=!_chatVisible; Reflow(); });
        _referenceToggle=Button("资料对照",ToggleReference);
        _referencePane=BuildReferencePane();
        _chapterHost=BuildChapterBar();
        _top=BuildToolbar();
        _desk=Layout("*","264,*,0",(_navigation,0,0),(BuildPaper(),0,1),(_assistant,0,2),(_referencePane,0,2));
        var footer=Layout("*","*,Auto,Auto",(_status,0,0),(_counts,0,1),(_goal,0,2));
        footer.Margin=new(16,5); footer.ColumnSpacing=16;
        _workspace=Layout("Auto,Auto,*,Auto","*",(_top,0,0),(_chapterHost,1,0),(_desk,2,0),(footer,3,0));
        _body.Children.Add(_library);
        _body.Children.Add(_workspace);
        _workspace.IsVisible=false;
        Content=_body;
        LoadPreferences();
        WireAutosave();
        WireEditing();
        InstallWritingAids();
        Closing += ClosingBook;
        Closed += (_,_) => { _closed = true; _timer.Stop(); _shelfRead?.Cancel(); Detach(); };
        Opened += (_,_) => _ = RefreshLibrary();
        Activated += (_,_) => { if(InBook) UpdateStats(); };
        AddHandler(KeyDownEvent, Shortcuts, RoutingStrategies.Tunnel);
    }

    private void Shortcuts(object? sender, KeyEventArgs e)
    {
        if(_running || _closing || e.Handled) return;
        if (RunWritingShortcut(e)) { e.Handled=true; return; }
        if (e.Key==Key.Escape && _focus) { ToggleFocus(); e.Handled=true; return; }
        if ((e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control))==0) return;
        bool shift=e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        Func<Task>? cmd=e.Key switch
        {
            Key.N => NewBook, Key.O => PickOpen, Key.S when InBook && shift => SaveAs,
            Key.S when InBook => ManualSave, Key.F when InBook => () => OpenSearch(shift),
            Key.H when InBook && e.KeyModifiers.HasFlag(KeyModifiers.Control) => () => OpenSearch(true),
            _ => null
        };
        if(cmd!=null) { e.Handled=true; Run(cmd); }
    }

    internal void ActivateFile(string path)
    {
        if (_closed || _closing) return;
        if (_running || !IsEnabled) { _queuedFile=path; return; }
        Activate();
        if (InBook && _store.Location==Path.GetFullPath(path)) return;
        Run(() => OpenPath(path));
    }

    // Serialize command transitions. Dialog owners and document activation can both be re-entered on macOS.
    private async void Run(Func<Task> action)
    {
        if (_running || _closed || _closing) return;
        _running=true;
        try { await action(); }
        catch(Exception ex) { if(!_closed) { Status(ex.Message); await Message(this,ex.Message); } }
        finally
        {
            _running=false;
            if (_queuedFile is { } file) { _queuedFile=null; Dispatcher.UIThread.Post(()=>ActivateFile(file)); }
        }
    }

    private void Status(string text)
    {
        _status.Text=text; ToolTip.SetTip(_status,text);
        if(!InBook) _shelfNotice.Text=text;
    }
    private Button Command(string label, Func<Task> action) => Button(label,()=>Run(action));

    private Button MenuFor(string title, params (string label,Func<Task> run)[] commands)
    {
        var menu=new ContextMenu();
        foreach(var (label,run) in commands)
        {
            var item=new MenuItem { Header=label };
            item.Click+=(_,_)=>Dispatcher.UIThread.Post(()=>Run(run));
            menu.Items.Add(item);
        }
        var trigger=new Button { Content=title+"  ▾", Padding=new(12,7), CornerRadius=new(6),
            VerticalAlignment=VerticalAlignment.Center };
        trigger.Click+=(_,_)=>menu.Open(trigger);
        trigger.ContextMenu=menu;
        return trigger;
    }
    private Control BuildToolbar()
    {
        var file=MenuFor("项目",("新建小说…",NewBook),("打开小说…",PickOpen),("修改书名与简介…",Rename),
            ("另存为墨舟文档…",SaveAs),("在文件夹中显示",RevealFile),
            ("导入 Word / EPUB…",ImportBook),("导出 Word…",()=>Export("docx")),("导出 EPUB…",()=>Export("epub")),
            ("导出纯文本…",()=>Export("txt")),("导出 Markdown…",()=>Export("md")),("打包备份 ZIP…",()=>Export("zip")),
            ("对比章节历史…",OpenComparison),("恢复历史版本…",()=>Restore(true)),("恢复上一次保存…",()=>Restore(false)),
            ("本机草稿与备份…",ShowProtection),("使用说明",Help),("版本与更新",Updates));
        var tools=MenuFor("创作工具",("全书查找…",()=>OpenSearch(false)),("查找并替换…",()=>OpenSearch(true)),
            ("撤销上次批量替换",UndoReplacement),("敏感词与错别字…",OpenProofread),("人物出场统计…",OpenCharacterStats),
            ("对比章节历史…",OpenComparison),("人物关系网…",OpenGraph),("剧情时间线…",()=>OpenPlanner(false)),
            ("伏笔与回收…",()=>OpenPlanner(true)),("写作目标与统计…",OpenGoals),("外观与排版…",Appearance),
            ("剧情核对与摘要…",OpenContinuity),("打字机模式 · 开 / 关",ToggleTypewriter),("自定义快捷键…",ShortcutDialog),
            ("保存选文为长期记忆",RememberSelection),("提取人物与设定…",ExtractFacts),("模型与 API 设置…",OpenApiSettings));
        var left=Row(Command("‹  书架",BackToShelf),file,tools);
        var right=Row(Command("保存",ManualSave),_zen,_referenceToggle,_chatToggle);
        _bookTitle.HorizontalAlignment=HorizontalAlignment.Center;
        var bar=Layout("*","Auto,*,Auto",(left,0,0),(_bookTitle,0,1),(right,0,2));
        bar.Margin=new(14,10); bar.ColumnSpacing=14;
        return bar;
    }

    private Control BuildNavigation()
    {
        var categories = new WrapPanel();
        foreach(var (key,label) in Sections)
        {
            var b=Button(label,()=>Section(key));
            b.Margin=new(2); b.FontSize=13; b.Padding=new(6,5);
            b.Width=74; b.HorizontalContentAlignment=HorizontalAlignment.Center;
            _sectionButtons.Add(key,b); categories.Children.Add(b);
        }
        var heading=Layout("*","*,Auto",(_heading,0,0),(Primary(Command("＋ 新建",AddEntry)),0,1));
        var bottom=Row(Command("上移",()=>Move(-1)),Command("下移",()=>Move(1)),Command("删除…",DeleteEntry));
        var extras=Row(Command("关系网",OpenGraph),Command("时间线",()=>OpenPlanner(false)),Command("伏笔",()=>OpenPlanner(true)));
        _entries.ItemTemplate=new FuncDataTemplate<NovelEntry>((item,_) =>
        {
            if(item==null) return null;
            var title=Label(item.Title,14,true);
            var meta=Label(EntrySubtitle(item),11); meta.Opacity=.68;
            var row=Column(title,meta); row.Spacing=3; row.Margin=new(2,4);
            ToolTip.SetTip(row, item.Title);
            return row;
        });
        var nav=Layout("Auto,Auto,Auto,*,Auto,Auto","*",(categories,0,0),(heading,1,0),(_filter,2,0),
            (_entries,3,0),(bottom,4,0),(extras,5,0));
        nav.RowSpacing=10; nav.Margin=new(12,16);
        _rail.Child=nav;
        return _rail;
    }
    private string EntrySubtitle(NovelEntry entry) =>
        (string.IsNullOrWhiteSpace(entry.Group) ? "" : entry.Group+"  ·  ")+_statistics.GetEntryStatistics(entry).WordCount.ToString("N0")+" 字";
    private Control BuildPaper()
    {
        var tags=Layout("*","*,*",(_group,0,0),(_tags,0,1)); tags.ColumnSpacing=8;
        _meta.Content=Column(tags,_summary);
        var metadata=Column(_title,_meta,_reminder);
        var details=new ScrollViewer { Content=metadata };
        void Fit() => details.MaxHeight=Math.Max(54,_sheet.Bounds.Height-(_gallery.IsVisible?_gallery.Bounds.Height:0)-154);
        _sheet.SizeChanged+=(_,_)=>Fit();
        _gallery.SizeChanged+=(_,_)=>Fit();
        _sheet.Child=Layout("Auto,*,Auto","*",(details,0,0),(_editor,1,0),(_gallery,2,0));
        var add=Primary(Command("新建条目", AddEntry));
        add.HorizontalAlignment=HorizontalAlignment.Center;
        var empty=Column(Label("没有可显示的条目",18,true),add);
        empty.HorizontalAlignment=HorizontalAlignment.Center; empty.VerticalAlignment=VerticalAlignment.Center;
        _empty.Child=empty;
        return new Grid { Children={_sheet,_empty} };
    }
    private void ToggleFocus()
    {
        _focus=!_focus; Reflow(); _editor.Focus();
    }
    private void Reflow()
    {
        bool showChat=_chatVisible && !_focus;
        _navigation.IsVisible=!_focus; _assistant.IsVisible=showChat;
        _desk.ColumnDefinitions[0].Width=new GridLength(_focus?0:264);
        _chapterHost.IsVisible=!_focus;
        _referenceToggle.IsVisible=!_focus;
        _referenceToggle.Content=_referenceOpen?"收起资料":"资料对照";
        _referencePane.IsVisible=_referenceOpen&&!_focus&&!showChat;
        _desk.ColumnDefinitions[2].Width=new GridLength(showChat||_referencePane.IsVisible?340:0);
        _chatToggle.IsVisible=!_focus;
        _zen.Content=_focus?"退出专注":"专注";
        _chatToggle.Content=showChat?"收起搭档":"写作搭档";
        _gallery.IsVisible=!_focus && _entry!=null;
        _meta.IsVisible=!_focus;
    }
}
