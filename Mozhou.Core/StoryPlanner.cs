using System.Globalization;

namespace Mozhou.Core;

public enum StoryOrder { Manual, Source, Time, Target }
public enum StoryFilter { All, Here, Pending, Due, Resolved, Broken }
public enum StoryState { Event, Pending, Due, Overdue, Resolved, Broken }

public sealed record StoryFields(string Title, string Group = "", string Tags = "", string Content = "",
    string? Source = null, string? Due = null, bool Resolved = false, string? Paid = null);
public sealed record StoryChapter(string Id, int Number, string Caption)
{
    public override string ToString() => Number > 0 ? $"{Number:D2}  {Caption}" : Caption;
}
public sealed record StoryItem(string Id, StoryFields Fields, StoryChapter? Source, StoryChapter? Due,
    StoryChapter? Paid, StoryState State)
{
    public string Label => State switch
    {
        StoryState.Event => Fields.Group.Length == 0 ? "时间待定" : Fields.Group,
        StoryState.Due => "本章回收", StoryState.Overdue => "已逾期",
        StoryState.Resolved => "已回收", StoryState.Broken => "检查章节",
        _ => Due == null ? "未定回收章" : "待回收"
    };
    public string Reference => State switch
    {
        StoryState.Broken => "原章节已删除或顺序有变",
        StoryState.Resolved when Paid != null => "回收于  " + Paid,
        _ when Due != null => "预计  " + Due,
        _ => Source?.ToString() ?? "未关联章节"
    };
}

// Project entry order is the author's custom sequence. Chapter numbers are always
// derived from the current manuscript, including after moving or restoring entries.
public sealed class StoryPlanner
{
    private readonly NovelProject _book;
    private readonly Dictionary<string, StoryChapter> _chapters;
    public IReadOnlyList<StoryChapter> Chapters { get; }
    public StoryChapter? Here { get; }

    public StoryPlanner(NovelProject book, string? currentChapterId)
    {
        _book = book;
        Chapters = book.Entries.Where(e => e.Kind == "chapter").Select((e, i) => new StoryChapter(e.Id, i + 1,
            string.IsNullOrWhiteSpace(e.Group) ? e.Title : e.Group + " · " + e.Title)).ToList();
        _chapters = Chapters.ToDictionary(c => c.Id, StringComparer.Ordinal);
        Here = Find(currentChapterId);
    }

    private StoryChapter? Find(string? id) => id == null ? null : _chapters.GetValueOrDefault(id);

    // Prefixes preserve link roles in the existing file format. Removing an earlier
    // chapter can never shift a target into the source slot. A paid marker may have no chapter.
    private const string At = "story:at:", Target = "story:due:", Done = "story:paid:";
    private static string? Reference(NovelEntry entry, string prefix) =>
        entry.LinkedIds.FirstOrDefault(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];

    private StoryItem Describe(NovelEntry entry)
    {
        bool clue = entry.Kind == "foreshadow";
        var paidId = clue ? Reference(entry, Done) : null;
        var fields = new StoryFields(entry.Title, entry.Group, entry.Tags, entry.Content,
            Reference(entry, At), clue ? Reference(entry, Target) : null, paidId != null, paidId == "" ? null : paidId);
        var source = Find(fields.Source); var due = Find(fields.Due); var paid = Find(fields.Paid);
        var state = (fields.Source != null && source == null) || (fields.Due != null && due == null) ||
                    (fields.Paid != null && paid == null) || due?.Number < source?.Number || paid?.Number < source?.Number
            ? StoryState.Broken
            : !clue ? StoryState.Event
            : fields.Resolved ? StoryState.Resolved
            : due == null || Here == null || due.Number > Here.Number ? StoryState.Pending
            : due.Number == Here.Number ? StoryState.Due : StoryState.Overdue;
        return new StoryItem(entry.Id, fields, source, due, paid, state);
    }

    public IReadOnlyList<StoryItem> Rows(bool clue, StoryOrder order = StoryOrder.Manual, StoryFilter filter = StoryFilter.All, string query = "")
    {
        var kind = clue ? "foreshadow" : "timeline";
        var rows = _book.Entries.Where(e => e.Kind == kind).Select(Describe);
        rows = filter switch
        {
            StoryFilter.Here => rows.Where(r => Here != null && (r.Source == Here || r.Due == Here || r.Paid == Here)),
            StoryFilter.Pending => rows.Where(r => !r.Fields.Resolved),
            StoryFilter.Due => rows.Where(r => r.State is StoryState.Due or StoryState.Overdue),
            StoryFilter.Resolved => rows.Where(r => r.Fields.Resolved),
            StoryFilter.Broken => rows.Where(r => r.State == StoryState.Broken),
            _ => rows
        };
        query = query.Trim();
        bool Match(string? field) => field?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        if (query.Length > 0)
            rows = rows.Where(row => Match(row.Fields.Title) || Match(row.Fields.Group) || Match(row.Fields.Tags) ||
                Match(row.Fields.Content) || Match(row.Source?.Caption) || Match(row.Due?.Caption) || Match(row.Paid?.Caption));
        return (order switch
        {
            StoryOrder.Time => rows.OrderBy(r => DateKey(r.Fields.Group)),
            StoryOrder.Source => rows.OrderBy(r => r.Source?.Number ?? int.MaxValue),
            StoryOrder.Target => rows.OrderBy(r => r.Due?.Number ?? int.MaxValue),
            _ => rows
        }).ToList();
    }

    private static readonly string[] Dates = ["yyyy-M-d", "yyyy/M/d", "yyyy年M月d日"];
    private static DateOnly DateKey(string time) => DateOnly.TryParseExact(time, Dates, CultureInfo.InvariantCulture,
        DateTimeStyles.AllowWhiteSpaces, out var date) ? date : DateOnly.MaxValue;

    public static string Save(NovelProject book, bool clue, string? id, StoryFields fields)
    {
        if (string.IsNullOrWhiteSpace(fields.Title)) throw new ArgumentException(clue ? "请填写伏笔名称。" : "请填写事件名称。");
        var kind = clue ? "foreshadow" : "timeline";
        var entry = id == null ? new NovelEntry { Kind = kind } : book.Entries.Find(e => e.Kind == kind && e.Id == id)
            ?? throw new ArgumentException("条目已不存在，请重新打开。");
        int Position(string? key)
        {
            if (key == null) return -1;
            int index = book.Entries.FindIndex(e => e.Kind == "chapter" && e.Id == key);
            if (index < 0) throw new ArgumentException("关联章节已删除，请重新选择章节或改为未关联。");
            return index;
        }
        var start = Position(fields.Source);
        if (clue && fields.Due != null && Position(fields.Due) < start)
            throw new ArgumentException("预计回收章节不能早于埋设章节。");
        if (clue && fields.Resolved && fields.Paid != null && Position(fields.Paid) < start)
            throw new ArgumentException("实际回收章节不能早于埋设章节。");

        entry.Title = fields.Title.Trim(); entry.Group = fields.Group.Trim();
        entry.Tags = fields.Tags.Trim(); entry.Content = fields.Content;
        entry.LinkedIds.RemoveAll(s => s != null && (s.StartsWith(At, StringComparison.Ordinal) ||
            s.StartsWith(Target, StringComparison.Ordinal) || s.StartsWith(Done, StringComparison.Ordinal)));
        if (fields.Source != null) entry.LinkedIds.Add(At + fields.Source);
        if (clue && fields.Due != null) entry.LinkedIds.Add(Target + fields.Due);
        if (clue && fields.Resolved) entry.LinkedIds.Add(Done + fields.Paid);
        entry.UpdatedAt = DateTimeOffset.Now;
        if (id == null) book.Entries.Add(entry);
        return entry.Id;
    }

    private static NovelEntry RequireItem(NovelProject book, string id) =>
        book.Entries.Find(e => e.Id == id && e.Kind is "timeline" or "foreshadow")
        ?? throw new ArgumentException("未找到对应的剧情事件或伏笔。");

    public static void Delete(NovelProject book, string id)
    {
        book.Entries.Remove(RequireItem(book, id));
        book.Relations.RemoveAll(r => r.FromId == id || r.ToId == id);
        foreach (var entry in book.Entries) entry.LinkedIds.RemoveAll(key => key == id);
    }

    public static bool Move(NovelProject book, string id, int step)
    {
        if (step is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(step));
        var entry = RequireItem(book, id);
        var entries = book.Entries;
        int index = entries.IndexOf(entry);
        for (int i = index + step; i >= 0 && i < entries.Count; i += step)
        {
            if (entries[i].Kind != entry.Kind) continue;
            (entries[index], entries[i]) = (entries[i], entries[index]);
            return true;
        }
        return false;
    }
}
