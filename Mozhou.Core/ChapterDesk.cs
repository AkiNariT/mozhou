using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mozhou.Core;

// Only IDs, selection and viewport coordinates are local. Chapter status and bin membership
// travel with the manuscript using the existing entry/linked-id representation.
public sealed class ChapterDesk
{
    public const string Bin = "chapter-bin";
    private const string StatusPrefix = "mozhou:chapter-status:";
    private const int TabLimit = 12;
    public static IReadOnlyList<string> StatusNames { get; } = new[] { "草稿", "待修改", "定稿" };

    public static int Status(NovelEntry entry) =>
        entry.LinkedIds.Contains(StatusPrefix + "final") ? 2 :
        entry.LinkedIds.Contains(StatusPrefix + "revise") ? 1 : 0;

    public static void SetStatus(NovelEntry entry, int stage)
    {
        if (entry.Kind != "chapter" || stage is < 0 or > 2)
            throw new InvalidOperationException("请选择有效章节和状态。");
        entry.LinkedIds.RemoveAll(s => s == StatusPrefix + "final" || s == StatusPrefix + "revise");
        if (stage != 0) entry.LinkedIds.Add(StatusPrefix + (stage == 2 ? "final" : "revise"));
        entry.UpdatedAt = DateTimeOffset.Now;
    }

    // Retain the original slot and every link/image. Old editors filter by Kind and can
    // round-trip this record even though they have no UI for restoring it.
    public static void Recycle(NovelProject book, string id) => Change(book, id, "chapter", Bin);
    public static void Restore(NovelProject book, string id) => Change(book, id, Bin, "chapter");
    private static void Change(NovelProject book, string id, string from, string to)
    {
        var entry = book.Entries.Find(x => x.Id == id && x.Kind == from)
            ?? throw new InvalidOperationException("章节已变化，请重新选择。");
        entry.Kind = to;
        entry.UpdatedAt = DateTimeOffset.Now;
    }

    public static void Purge(NovelProject book, string id)
    {
        if (book.Entries.RemoveAll(x => x.Id == id && x.Kind == Bin) != 1)
            throw new InvalidOperationException("回收站内没有这个章节。");
        book.Relations.RemoveAll(r=> r.FromId == id || r.ToId == id);
        foreach (var other in book.Entries) other.LinkedIds.RemoveAll(key=>key==id);
    }

    public static IEnumerable<IGrouping<string,NovelEntry>> Volumes(NovelProject book,bool bin)
        => book.Entries.Where(x=>x.Kind==(bin?Bin:"chapter"))
            .GroupBy(x=>string.IsNullOrWhiteSpace(x.Group) ? "未分卷" : x.Group.Trim());

    public sealed record Position(int Caret, double Top);
    private sealed class State
    {
        public Dictionary<string,string> Last { get; set; } = new();
        public Dictionary<string,Position> Positions { get; set; } = new();
        public List<string> Tabs { get; set; } = new();
    }
    private readonly State state = new();
    private readonly string path;

    public ChapterDesk(string root, string location, NovelProject book)
    {
        var full = Path.GetFullPath(location);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full+"\0"+book.Id)));
        path = Path.Combine(root,"Workspace",key+".json");
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 8*1024*1024) return;
            var read = JsonSerializer.Deserialize<State>(File.ReadAllBytes(path));
            if (read is not { Last: not null, Positions: not null, Tabs: not null }) return;
            foreach (var item in book.Entries)
            {
                if (read.Last.GetValueOrDefault(item.Kind)==item.Id) state.Last[item.Kind]=item.Id;
                if (read.Positions.GetValueOrDefault(item.Id) is { Caret: >=0, Top: >=0 } position)
                    state.Positions[item.Id]=position;
            }
            state.Tabs.AddRange(read.Tabs.Where(id=>!string.IsNullOrEmpty(id)).Distinct().Take(TabLimit));
        }
        catch (Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public string? Last(string section) => state.Last.GetValueOrDefault(section);
    public Position Read(NovelEntry item)
    {
        if(!state.Positions.TryGetValue(item.Id,out var pos)) return new(0,0);
        var i=Math.Clamp(pos.Caret,0,item.Content.Length);
        if (i>0 && i<item.Content.Length && char.IsLowSurrogate(item.Content[i])) i--;
        return new(i,pos.Top);
    }
    public void Remember(NovelEntry? item, int caret, double top)
    {
        if (item == null) return;
        state.Positions[item.Id]=new(Math.Max(0,caret),double.IsFinite(top)?Math.Max(0,top):0);
    }
    public void Visit(NovelEntry item)
    {
        state.Last[item.Kind]=item.Id;
        if (item.Kind!="chapter" || state.Tabs.Contains(item.Id)) return;
        if(state.Tabs.Count>=TabLimit) state.Tabs.RemoveAt(0);
        state.Tabs.Add(item.Id);
    }
    public IReadOnlyList<NovelEntry> Tabs(NovelProject book)
    {
        var open = state.Tabs.ToHashSet();
        var items = book.Entries.Where(e=>e.Kind=="chapter" && open.Contains(e.Id)).ToDictionary(e=>e.Id);
        state.Tabs.RemoveAll(id=>!items.ContainsKey(id));
        return state.Tabs.ConvertAll(id=>items[id]);
    }
    public string? Close(string id)
    {
        var i=state.Tabs.IndexOf(id);
        if (i<0) return null;
        state.Tabs.RemoveAt(i);
        return state.Tabs.Count==0?null:state.Tabs[Math.Min(i,state.Tabs.Count-1)];
    }
    public void Persist()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(stream,state);
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
