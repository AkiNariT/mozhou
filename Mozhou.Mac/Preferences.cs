using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using System.Diagnostics;
using System.Text.Json;
using static Mozhou.Mac.Ui;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private sealed record Preferences(bool Dark=false,string Font="",int Size=18,double Spacing=1.8);
    private Preferences _prefs=new();
    private string PrefFile=>Path.Combine(DataRoot,"Appearance.json");
    private void LoadPreferences()
    {
        try
        {
            if(File.Exists(PrefFile))
            {
                var p=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PrefFile));
                if(p is { Size:>=12 and <=36,Spacing:>=1 and <=3,Font.Length:<256 })_prefs=p;
            }
            SetAppearance(_prefs);
        }
        catch { SetAppearance(_prefs=new Preferences()); }
    }
    private void SetAppearance(Preferences p)
    {
        Application.Current!.RequestedThemeVariant=p.Dark?ThemeVariant.Dark:ThemeVariant.Light;
        Background=Brush.Parse(p.Dark?"#1D2125":"#F6F4EF");
        _rail.Background=Brush.Parse(p.Dark?"#252A2D":"#F0EEE8");
        _sheet.Background=Brush.Parse(p.Dark?"#202528":"#FFFEFB");
        _editor.FontFamily=p.Font.Length==0?FontFamily.Default:new FontFamily(p.Font);
        _editor.FontSize=p.Size;
        _editor.LineHeight=p.Size*p.Spacing;
    }
    private async Task Appearance()
    {
        var win=Dialog("外观与排版",550,450);
        var dark=new CheckBox {Content="深色主题",IsChecked=_prefs.Dark};
        var names=new[]{"系统默认"}.Concat(FontManager.Current.SystemFonts.Select(f=>f.Name).Distinct().OrderBy(x=>x)).ToArray();
        var fonts=new ComboBox { ItemsSource=names, SelectedIndex=Math.Max(0,Array.IndexOf(names,_prefs.Font)), HorizontalAlignment=HorizontalAlignment.Stretch };
        var size=new NumericUpDown {Minimum=12,Maximum=36,Value=_prefs.Size,Increment=1,FormatString="0"};
        var height=new NumericUpDown {Minimum=1,Maximum=3,Value=(decimal)_prefs.Spacing,Increment=.1m,FormatString="0.0"};
        var example=new TextBlock {Text="窗外的风吹开了一页书。\n落在纸面上的光，恰好停在那一行。", TextWrapping=TextWrapping.Wrap};
        Preferences Read()=>new(dark.IsChecked==true,fonts.SelectedIndex<=0?"":names[fonts.SelectedIndex],
            (int)(size.Value??18),(double)(height.Value??1.8m));
        void Sample()
        {
            var p=Read();
            win.RequestedThemeVariant=p.Dark?ThemeVariant.Dark:ThemeVariant.Light;
            example.FontFamily=p.Font.Length==0?FontFamily.Default:new FontFamily(p.Font);
            example.FontSize=p.Size;example.LineHeight=p.Size*p.Spacing;
        }
        dark.IsCheckedChanged+=(_,_)=>Sample();fonts.SelectionChanged+=(_,_)=>Sample();
        size.ValueChanged+=(_,_)=>Sample();height.ValueChanged+=(_,_)=>Sample(); Sample();
        var settings=Layout("Auto,Auto,Auto","90,*",(Label("正文字体"),0,0),(fonts,0,1),
            (Label("字号"),1,0),(size,1,1),(Label("行距倍数"),2,0),(height,2,1)); settings.RowSpacing=10;
        var actions=Row(Button("取消",()=>win.Close(false)),Primary(Button("应用",()=>win.Close(true))));
        actions.HorizontalAlignment=HorizontalAlignment.Right;
        win.Content=Layout("Auto,Auto,20,*,Auto","*",(dark,0,0),(settings,1,0),
            (new ScrollViewer { Content=example },3,0),(actions,4,0));
        if (!await win.ShowDialog<bool>(this))return;
        var next=Read();Directory.CreateDirectory(DataRoot);
        string tmp=PrefFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(next));File.Move(tmp,PrefFile,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
        SetAppearance(_prefs=next);
    }

    private async Task Help()
    {
        var win=Dialog("墨舟使用说明",620,550);
        var body=Column();
        void SectionHelp(string title, string text)
        {
            var heading=Label(title,17,true);
            heading.Margin=new Thickness(0,10,0,0);
            body.Children.Add(heading);
            body.Children.Add(new TextBlock { Text=text,TextWrapping=TextWrapping.Wrap,LineHeight=24 });
        }
        SectionHelp("新建与保存","新建小说后，选择「正文写作 → ＋ 新建」添加章节。停止输入片刻会自动保存，按 ⌘S 可立即保存。发生冲突时请先用 ⇧⌘S 另存副本，或从「项目」导出正文。");
        SectionHelp("整理与写作","拖动章节到另一章的上半部或下半部即可排序，请先清空筛选。⌘F 查找，⇧⌘F 替换。点下方净增字数调整目标。时间线、伏笔、校对、历史对比和外观设置都在「创作工具」中。");
        SectionHelp("在 Mac 和 Windows 间移动","两端都可编辑 .mozhou 文件。先保存并退出，再复制完整文件。同一时间只在一台设备上编辑。旧目录请先打开 project.mozhou.json，再从「项目」另存为新文档。");
        SectionHelp("历史与备份","在「项目」中恢复上一次保存或选择最近 30 份历史。恢复书稿不会回退聊天。ZIP 备份解压后从旧目录打开。Word 和 EPUB 仅用于正文交换。");
        SectionHelp("写作搭档","在右上角连接 Codex 或配置自定义服务。先查看上下文，再决定是否发送。临时密钥关书后清除。分享书稿前请检查对话、记忆、人物资料和图片。");
        SectionHelp("本机资料","书架、词表、别名、统计和服务配置由每台电脑单独保存。可在「版本与更新」里打开资料目录。");
        win.Content=Layout("*,12,Auto","*",(new ScrollViewer { Content=body },0,0),(Button("关闭",win.Close),2,0));
        await win.ShowDialog(this);
    }
    private async Task Updates()
    {
        var win=Dialog("版本与更新",550,355);
        const string page="https://github.com/AkiNariT/mozhou/releases";
        var result=new TextBlock { Text="在发布页下载适合本机芯片的 Mac 版本。升级前请备份并退出墨舟。\n移除应用不会删除书稿和本机资料。",TextWrapping=TextWrapping.Wrap };
        var check=Button("检查 Mac 更新",()=>{});
        check.Click+=async (_,_) =>
        {
            check.IsEnabled=false;
            try
            {
                using var http=new HttpClient { Timeout=TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozhou-Mac/1.0");
                using var data=JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/AkiNariT/mozhou/releases"));
                string chip=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture==System.Runtime.InteropServices.Architecture.Arm64?"arm64":"x64";
                string? latest=null;
                foreach(var r in data.RootElement.EnumerateArray())
                {
                    if(r.GetProperty("draft").GetBoolean())continue;
                    if(r.GetProperty("assets").EnumerateArray().Any(a=>
                        a.GetProperty("state").GetString()=="uploaded" &&
                        a.GetProperty("name").GetString()!.EndsWith($"osx-{chip}.zip",StringComparison.OrdinalIgnoreCase)))
                        { latest=r.GetProperty("tag_name").GetString(); break; }
                }
                result.Text=latest==null?"当前发布列表中未找到适用于本机的 Mac 下载包。":"最近可用的 Mac 版本为 "+latest+"。可在发布页查看说明。";
            }
            catch(Exception ex){result.Text="无法查询版本。"+ex.Message;}
            finally{check.IsEnabled=true;}
        };
        void Reveal(string file)
        {
            try { Process.Start(new ProcessStartInfo(file){UseShellExecute=true}); }
            catch(Exception e){result.Text=e.Message;}
        }
        var location=Button("本机资料",()=>{Directory.CreateDirectory(DataRoot);Reveal(DataRoot);});
        var line=Row(check,Button("打开发布页",()=>Reveal(page)),location,Button("关闭",()=>win.Close()));
        win.Content=Column(Label("墨舟   1.0.0 Preview 2",23,true),Label("Mac 版  ·  与 Windows 共用 .mozhou 书稿"),
            result,new TextBox { Text=DataRoot, IsReadOnly=true, TextWrapping=TextWrapping.Wrap },line);
        await win.ShowDialog(this);
    }
}
