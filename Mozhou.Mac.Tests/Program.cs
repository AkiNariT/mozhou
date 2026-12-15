using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Mozhou.Core;
using System.Diagnostics;
using System.Reflection;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static int _passed;
    private static string? _previewRoot;
    private static void Snapshot(Window window, string key)
    {
        if (_previewRoot==null) return;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(_previewRoot,key+".png"));
    }
    private static void Check(bool ok,string name)
    {
        if(!ok) throw new InvalidOperationException(name);
        _passed++;
        Console.WriteLine("PASS "+name);
    }
    [STAThread]
    public static int Main(string[] args)
    {
        var root=Directory.CreateTempSubdirectory("mozhou-mac-regression-").FullName;
        try
        {
            if(args is ["--snapshots",var path]) _previewRoot=Directory.CreateDirectory(path).FullName;
            AppBuilder.Configure<App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions{UseHeadlessDrawing=false})
                .SetupWithoutStarting();
            Console.WriteLine($"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} · .NET {Environment.Version}");
            MainChecks(root);
            WorkspaceChecks(root);
            SustainedTyping(root);
            TestTools();
            GraphImageTests();
            AiChecks(root);
            ContinuityChecks();
            Console.WriteLine($"All {_passed} checks passed.");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine($"FAIL after {_passed} checks\n{e}");return 1;}
        finally{Directory.Delete(root,true);}
    }
    private static void Until(Func<bool> done)
    {
        var clock=Stopwatch.StartNew();
        while(!done())
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
            if(clock.Elapsed.TotalSeconds>30) throw new TimeoutException("UI 操作超时。");
        }
        Dispatcher.UIThread.RunJobs();
    }
    private static void Wait(Task work)
    {
        Until(()=>work.IsCompleted);
        work.GetAwaiter().GetResult();
    }

    private static void MainChecks(string root)
    {
        var book=ProjectContent.CreateDemo();
        var original=book.Entries[0];
        var two=ProjectContent.CreateEntry("chapter"); two.Title="第二章"; two.Content="雨已停。";
        book.Entries.Add(two);
        var file=Path.Combine(root,"海风 星辰 📖.mozhou");
        using(var writer=new ProjectStore(file))writer.Save(book);
        var ui=new MainWindow(root);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        T Get<T>(string field)=>(T)ui.GetType().GetField(field,flags)!.GetValue(ui)!;
        object? Call(string command,params object[] args)=>ui.GetType().GetMethod(command,flags)!.Invoke(ui,args);
        void RunUi(string method,params object[] args)=>Wait((Task)Call(method,args)!);
        NovelProject Read(string source)
        {
            using var reader=new ProjectStore(source);
            return reader.Load();
        }
        ui.Show(); Dispatcher.UIThread.RunJobs();
        Check(!Get<Control>("_workspace").IsVisible && Get<Control>("_library").IsVisible,"启动进入书架");
        RunUi("OpenPath",file,false);
        var editor=Get<TextBox>("_editor");
        var model=Get<NovelProject>("_project");
        Check(editor.Text==original.Content && model.Relations.Count==4 && !Get<bool>("_dirty"),"含中文、空格和表情符号的路径打开与人物关系");
        Check(Get<ListBox>("_entries").ItemCount==2 && !Get<Control>("_assistant").IsVisible,"按分类加载章节，初始收起助手");
        Check(new BookshelfStore(root).Read().Single().Folder==file,"书架使用真实路径");
        Snapshot(ui,"editor");
        var reference=ui.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b=>b.Content as string=="资料对照");
        Check(reference!=null,"写作区提供资料对照入口");
        void ClickReference()=>reference!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        ClickReference();
        var referenceText=ui.GetLogicalDescendants().OfType<TextBox>().Single(b=>b.Name=="ReferenceText");
        Check(referenceText.IsReadOnly && referenceText.IsEffectivelyVisible &&
              referenceText.Text!.Contains("修复师") && editor.Text==original.Content,"双栏只读人设，与正文互不干扰");
        Snapshot(ui,"reference");
        ClickReference();
        Check(!referenceText.IsEffectivelyVisible && !Get<bool>("_dirty"),"关闭对照不改稿");
        ui.Width=980; ui.Height=650;
        Get<Button>("_chatToggle").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Snapshot(ui,"narrow");
        Get<Button>("_chatToggle").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        ui.Width=1280; ui.Height=840;
        var revision=Get<long>("_revision");
        Call("Section","character");
        Check(Get<ListBox>("_entries").ItemCount==4 && Get<TextBox>("_title").Text=="林知夏","人物切换");
        Call("Section","chapter");
        Check(Get<long>("_revision")==revision && !editor.CanUndo,"切换章节不增加历史或跨章撤销");
        Call("ToggleFocus");
        Check(!Get<Control>("_navigation").IsVisible && !Get<Control>("_gallery").IsVisible,"专注写作隐藏侧栏与图库");
        Call("ToggleFocus");
        Get<TextBox>("_tags").Text="雨，海";
        Get<TextBox>("_summary").Text="港口旧事";
        Get<TextBox>("_group").Text="第一卷";
        const string content="明月照海。\r\n第二行　𠮷野\n末行✨";
        editor.Text=content;
        Check(Get<bool>("_dirty") && model.Entries[0].Content==content,"同步保留混合换行、全角空格与非 BMP 字符");
        var initial=(Task<bool>)Call("FlushAsync")!;
        editor.Text=content+"续";
        var second=(Task<bool>)Call("FlushAsync")!;
        Wait(Task.WhenAll(initial,second));
        var after=Read(file);
        Check(initial.Result&&second.Result&&after.Entries[0].Content==content+"续" && !Get<bool>("_dirty"),"后台写入中再次输入，关书前落盘最新版本");
        Check(after.Entries[0].Tags=="雨，海" && after.Entries[0].Summary=="港口旧事" && after.Entries[0].Group=="第一卷","元数据一并保存");
        var ledger=new WritingLedger(root,file,book.Id);
        Check(ledger.Read().Days.Values.Sum()==ProjectContent.CountWords(content+"续")-ProjectContent.CountWords(original.Content),"连续编辑只累计实际净增");
        editor.Text+="尾声";
        // RunJobs alone never advances platform timers. Enter the headless event loop as the desktop does.
        using(var delay=new CancellationTokenSource(1600))
            Dispatcher.UIThread.MainLoop(delay.Token);
        Until(()=>!Get<bool>("_dirty"));
        Check(Read(file).Entries[0].Content.EndsWith("尾声"),"750 ms 自动保存无需手动触发");
        var store=Get<ProjectStore>("_store");
        Check(store.ListHistory().Count>=2,"自动保存形成可恢复归档");
        Task restore=(Task)Call("Restore",true)!;
        Until(()=>ui.OwnedWindows.Any(w=>w.Title=="选择要恢复的版本"));
        var choose=ui.OwnedWindows.Single(w=>w.Title=="选择要恢复的版本");
        void Press(Window w, string caption) => w.GetLogicalDescendants().OfType<Button>().First(b=>Equals(b.Content,caption))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Press(choose,"选择");
        Until(()=>ui.OwnedWindows.Any(w=>w.Title=="墨舟"));
        Press(ui.OwnedWindows.Single(w=>w.Title=="墨舟"),"继续");
        Wait(restore);
        Check(editor.Text==content+"续" && Read(file).Entries[0].Content==editor.Text,"通过版本选择窗口恢复并持久化");
        Task goBack=(Task)Call("Restore",false)!;
        Until(()=>ui.OwnedWindows.Any(w=>w.Title=="墨舟"));
        Press(ui.OwnedWindows.Single(w=>w.Title=="墨舟"),"继续");
        Wait(goBack);
        Check(editor.Text==content+"续尾声" && Read(file).Entries[0].Content==editor.Text,"恢复前一版取回最新编辑");
        var filter=Get<TextBox>("_filter");filter.Text="雨已停";
        Check(Get<ListBox>("_entries").ItemCount==1 && editor.Text==two.Content,"过滤正文并导航");
        RunUi("Reorder",two.Id,original.Id,false);
        Check(Read(file).Entries[0].Id==original.Id,"筛选模式禁止重排");
        filter.Text="";
        Dispatcher.UIThread.RunJobs();ui.UpdateLayout();
        var list=Get<ListBox>("_entries");
        var start=list.ContainerFromIndex(1)!.TranslatePoint(new Point(30,16),ui)!.Value;
        var end=list.ContainerFromIndex(0)!.TranslatePoint(new Point(30,8),ui)!.Value;
        ui.MouseDown(start,MouseButton.Left);
        ui.MouseMove(end,RawInputModifiers.LeftMouseButton);
        ui.MouseUp(end,MouseButton.Left);
        Until(()=>!Get<bool>("_running"));
        Check(Get<NovelProject>("_project").Entries[0].Id==two.Id,"鼠标拖放完整路径命中目标行");
        var moved=Read(file);
        Check(moved.Entries[0].Id==two.Id && moved.Entries[1].Id==book.Entries[1].Id && moved.Relations.Count==4,"跨人设槽位拖放后持久化章节顺序");
        var hit=BookSearch.Find(moved,"旧事",SearchArea.All,false).Single(x=>x.Field==TextPart.Summary);
        Call("RevealField",hit,0);
        Check(Get<TextBox>("_summary").SelectedText=="旧事" && Get<Expander>("_meta").IsExpanded,"查找结果定位到摘要");
        var edit=Get<NovelProject>("_project");
        Call("Navigate",edit.Entries[0],1,2);
        Check(editor.SelectedText==two.Content.Substring(1,2),"定位到正文选区");
        var text=Path.Combine(root,"export.txt");
        store.ExportText(text);
        Check(File.ReadAllText(text).Contains("尾声"),"导出读取活动模型");
        foreach(var ext in new[]{"docx","epub"})
        {
            var destination=Path.Combine(root,"导出."+ext);
            store.ExportPublication(destination);
            var imported=BookExchange.Import(destination);
            Check(imported.Entries.Count==2 && imported.Entries.Last().Content.Contains("尾声"),ext+" 导入导出往返");
        }
        var zip=Path.Combine(root,"恢复.zip");store.CreateBackup(zip);
        var folder=Path.Combine(root,"解压");System.IO.Compression.ZipFile.ExtractToDirectory(zip,folder);
        Check(Read(folder).Id==book.Id,"ZIP 备份还原为旧目录格式");
        var newest=store.ListHistory().First();
        var previous=store.ReadChapterHistory(newest);
        Check(previous.Any(e=>e.Id==original.Id),"历史章节可读取");
        RunUi("BackToShelf");
        var styling=(Task)Call("Appearance")!;
        Until(()=>ui.OwnedWindows.Any(w=>w.Title=="外观与排版"));
        var look=ui.OwnedWindows.Single(w=>w.Title=="外观与排版");
        look.GetLogicalDescendants().OfType<CheckBox>().First().IsChecked=true;
        Press(look,"应用");
        Wait(styling);
        Check(File.Exists(Path.Combine(root,"Appearance.json")) &&
            Application.Current!.RequestedThemeVariant==Avalonia.Styling.ThemeVariant.Dark,"深色主题保存到本机资料目录");
        Snapshot(ui,"library");
        Check(!Get<bool>("_dirty") && Get<NovelProject>("_project").Entries.Count==0 && string.IsNullOrEmpty(editor.Text)
            && Get<ListBox>("_entries").ItemCount==0 && !editor.CanUndo,"回书架清理编辑器、撤销和列表");
        RunUi("OpenPath",Path.Combine(folder,"project.mozhou.json"),false);
        Check(!Get<ProjectStore>("_store").IsDocument && editor.Text==two.Content,"旧目录可编辑");
        editor.Text="正在关闭时的修改";
        ui.Close();
        Until(()=>!ui.IsVisible);
        Check(Read(folder).Entries[0].Content=="正在关闭时的修改","关闭前强制完成未提交编辑");
        Check(Read(file).Entries[0].Content==two.Content,"编辑副本不影响原始单文件");

        ui=new MainWindow(root);ui.Show();
        RunUi("OpenPath",file,false);
        using(var other=new ProjectStore(file))
        {
            var latest=other.Load();latest.Entries[0].Content="外部保存"; other.Save(latest);
        }
        editor=Get<TextBox>("_editor"); editor.Text="窗口内未保存";
        var refused=(Task<bool>)Call("FlushAsync")!;Wait(refused);
        Check(!refused.Result && Get<bool>("_dirty") && Read(file).Entries[0].Content=="外部保存","并发写入拒绝覆盖外部版本");
        string rescue=Path.Combine(root,"抢救.mozhou");
        Get<ProjectStore>("_store").SaveDocumentCopy(rescue,Get<NovelProject>("_project"));
        Check(Read(rescue).Entries[0].Content=="窗口内未保存" && Read(file).Entries[0].Content=="外部保存","冲突后可另存未保存的副本");
        RunUi("OpenPath",rescue,true);
        ui.Close(); Until(()=>!ui.IsVisible);
    }
}
