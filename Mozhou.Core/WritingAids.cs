using System.Text.Json;

namespace Mozhou.Core;

public static class WritingAids
{
    public static string? Person(NovelProject project,string text,int at)
    {
        if ((uint)at >= (uint)text.Length) return null;
        NovelEntry? best=null;
        bool ambiguous=false;
        foreach(var entry in project.Entries)
        {
            string name=entry.Title;
            if (entry.Kind!="character" || name.Length is 0 or >128 || string.IsNullOrWhiteSpace(name)
                || best!=null && name.Length<best.Title.Length) continue;
            int begin=Math.Max(0,at-name.Length+1);
            int end=(int)Math.Min(text.Length,(long)at+name.Length);
            if (!text.AsSpan(begin,end-begin).Contains(name.AsSpan(),StringComparison.Ordinal)) continue;
            ambiguous=best!=null && name.Length==best.Title.Length;
            best=entry;
        }
        if(best==null) return null;
        if(ambiguous) return "此处匹配多份档案，请打开资料对照选择人物。";
        string profile=string.IsNullOrWhiteSpace(best.Summary)?best.Content:best.Summary;
        if(profile.Length>180)profile=profile[..(char.IsHighSurrogate(profile[179])?179:180)]+"…";
        return best.Title+"\n"+profile;
    }

    public sealed record Day(DateOnly Date,int Column,int Row,long Net,bool Future,string Color)
    {
        public string Caption => Future ? $"{Date.Day}" : $"{Date.Day}  {Net:+#,0;-#,0;0}";
        public string Detail => Future ? $"{Date:yyyy-MM-dd}" : $"{Date:yyyy-MM-dd}　净增 {Net:+#,0;-#,0;0} 字";
    }

    public static List<Day> Calendar(WritingTotals totals,DateOnly month, DateOnly today)
    {
        var first=new DateOnly(month.Year,month.Month,1);
        int offset=((int)first.DayOfWeek+6)%7;
        var dates=Enumerable.Range(0,DateTime.DaysInMonth(first.Year,first.Month)).Select(first.AddDays).ToArray();
        double peak=Math.Max(1,dates.Where(d=>d<=today).Select(d=>Math.Abs((double)totals.Net(d))).DefaultIfEmpty().Max());
        var result=new List<Day>();
        for(int i=0;i<dates.Length;i++)
        {
            var d=dates[i]; long n=d>today?0:totals.Net(d);
            int alpha=(int)(35+120*Math.Abs((double)n)/peak);
            string color=d>today?"#00000000":n==0?"#13808080":$"#{alpha:X2}"+(n<0?"C65B49":"389B82");
            result.Add(new(d,(offset+i)%7,(offset+i)/7,n,d>today,color));
        }
        return result;
    }
}

public sealed class WritingBindings
{
    public static readonly string[] Actions=["资料对照","专注写作","打字机模式","剧情核对与摘要","章节历史对比","写作日历"];
    // Only offer extra bindings. Never intercept plain text, standard undo/redo or file shortcuts.
    public static readonly string[] Keys=["","B","D","E","G","H","J","K","L","M","P","R","T","U","Y"];
    private readonly string[] keys=Enumerable.Repeat("",Actions.Length).ToArray();
    private static string PathAt(string root)=>Path.Combine(root,"WriterShortcuts.json");
    public int Find(string key)=>key.Length==0?-1:Array.IndexOf(keys,key);
    public string Get(int action)=>keys[action];
    public void Set(int action,string key)
    {
        if(!Keys.Contains(key))throw new ArgumentException("快捷键不在可用列表中。");
        int previous=Find(key);
        if(previous>=0 && previous!=action)throw new ArgumentException($"「{Actions[previous]}」与「{Actions[action]}」的快捷键重复。");
        keys[action]=key;
    }
    public static WritingBindings Load(string root)
    {
        try
        {
            var file=new FileInfo(PathAt(root));
            if(file.Exists && file.Length < 4096 && JsonSerializer.Deserialize<string[]>(File.ReadAllText(file.FullName)) is {} values)
            {
                var result=new WritingBindings();
                for(int i=0;i<Math.Min(values.Length,Actions.Length);i++) result.Set(i,values[i]);
                return result;
            }
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException){}
        return new();
    }
    public void Save(string root)
    {
        Directory.CreateDirectory(root);
        var dest=PathAt(root);
        var temp=dest+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(keys)); File.Move(temp,dest,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
}
