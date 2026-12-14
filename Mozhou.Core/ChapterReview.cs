using System.Security.Cryptography;

namespace Mozhou.Core;

public sealed partial class ProjectStore
{
    // A recent comparison normally uses the default archive and two user selections.
    // Keep only immutable text projections and bound both count and estimated size.
    private sealed record Preview(string Digest, string BookId, IReadOnlyList<ChapterText> Chapters, long Size);
    private readonly List<Preview> _previews = [];
    private const int PreviewBudget = 20 * 1024 * 1024;

    // Unlike restore, inspecting the text neither changes the active model and its
    // optimistic baseline nor requires old image files to be present.
    public IReadOnlyList<ChapterText> ReadChapterHistory(string name)
    {
        ThrowIfDisposed();
        SingleFileDocument.ValidateName(name);
        if (!name.StartsWith("backups/", StringComparison.Ordinal)) throw new InvalidDataException("请选择保存历史。");
        if (_baseline == null) throw new InvalidOperationException("请先打开书稿。");
        // Still read and fingerprint the exact stored bytes: a different window may
        // remove or replace an archive, even under the same name and timestamp.
        var bytes = IsDocument
            ? new SingleFileDocument(Location).ReadStoredHistory(name) ?? throw new FileNotFoundException("历史版本已不存在。")
            : ReadLegacyHistory(name);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        lock (_previews)
        {
            var hit = _previews.Find(x => x.Digest == digest);
            if (hit != null)
            {
                EnsureProjectId(hit.BookId);
                _previews.Remove(hit);
                _previews.Add(hit);
                return hit.Chapters;
            }
        }
        var archived = Parse(IsDocument ? HistoryStorage.Decode(name, bytes) : bytes);
        EnsureProjectId(archived.Id);
        var chapters = ChapterReview.Capture(archived);
        long size = chapters.Sum(c => 256L + 2L * (c.Id.Length + c.Title.Length + c.Group.Length +
            c.Summary.Length + c.Tags.Length + c.Content.Length));
        if (size <= PreviewBudget)
        {
            lock (_previews)
            {
                ThrowIfDisposed();
                _previews.RemoveAll(x => x.Digest == digest);
                while (_previews.Count >= 3 || _previews.Sum(x => x.Size) + size > PreviewBudget)
                    _previews.RemoveAt(0);
                _previews.Add(new(digest, archived.Id, chapters, size));
            }
        }
        return chapters;
    }
}

public sealed record ChapterText(string Id, int Number, string Title, string Group, string Summary, string Tags, string Content);

public sealed record ChapterPair(ChapterText? Left, ChapterText? Right)
{
    public string Id => (Right ?? Left)!.Id;
    public string Title => (Right ?? Left)!.Title;
    public string State => Left == null ? "新增" : Right == null ? "移除" :
        Left.Title != Right.Title || Left.Group != Right.Group || Left.Tags != Right.Tags || Left.Summary != Right.Summary ||
        Left.Content != Right.Content ? "修改" : Left.Number != Right.Number ? "调序" : "相同";
    public override string ToString() => $"{(Right ?? Left)!.Number:D2}　{Title}　·　{State}";
}

public sealed record ChapterLine(string Field, int? OldNumber, int? NewNumber, string? Before, string? After)
{
    public bool Changed => Before != After;
    public string OldLabel => Field.Length > 0 ? Field : OldNumber?.ToString() ?? "";
    public string NewLabel => Field.Length > 0 ? Field : NewNumber?.ToString() ?? "";
    private readonly (string Start, string End) bounds = Common(Before, After);
    public string Prefix => bounds.Start;
    public string Suffix => bounds.End;
    public string OldMark => Mark(Before);
    public string NewMark => Mark(After);
    private string Mark(string? value) => value == null ? "" : value[Prefix.Length..(value.Length-Suffix.Length)];

    private static (string,string) Common(string? a, string? b)
    {
        if (a == null || b == null) return ("","");
        if (a == b) return (a,"");
        int limit=Math.Min(a.Length,b.Length), prefix=0, suffix=0;
        while (prefix<limit && a[prefix]==b[prefix]) prefix++;
        if (prefix>0 && char.IsHighSurrogate(a[prefix-1])) prefix--;
        while (suffix<limit-prefix && a[^(suffix+1)]==b[^(suffix+1)]) suffix++;
        if (suffix>0 && char.IsLowSurrogate(a[^suffix])) suffix--;
        return (a[..prefix],a[^suffix..]);
    }
}

public static class ChapterReview
{
    public static IReadOnlyList<ChapterText> Capture(NovelProject book) =>
        Array.AsReadOnly(book.Entries.Where(x => x.Kind == "chapter")
            .Select((x,i) => new ChapterText(x.Id,i+1,x.Title,x.Group,x.Summary,x.Tags,x.Content)).ToArray());

    public static List<ChapterPair> Pair(IReadOnlyList<ChapterText> left, IReadOnlyList<ChapterText> right)
    {
        var remaining = left.ToDictionary(x=>x.Id);
        var result = new List<ChapterPair>();
        foreach (var item in right)
        {
            remaining.Remove(item.Id, out var old);
            result.Add(new(old,item));
        }
        foreach (var old in left) if (remaining.ContainsKey(old.Id)) result.Add(new(old,null));
        return result;
    }

    public static List<ChapterLine> Compare(ChapterPair pair, CancellationToken token=default)
    {
        var old = pair.Left; var next = pair.Right;
        var changes = new List<ChapterLine>();
        void Meta(string field,string? before,string? after)
        {
            if (before != after && !(string.IsNullOrEmpty(before) && string.IsNullOrEmpty(after)))
                changes.Add(new(field,null,null,before,after));
        }
        Meta("顺序",old?.Number.ToString(),next?.Number.ToString());
        Meta("章名",old?.Title,next?.Title); Meta("分卷",old?.Group,next?.Group);
        Meta("标签",old?.Tags,next?.Tags); Meta("摘要",old?.Summary,next?.Summary);
        changes.AddRange(Lines(old?.Content,next?.Content,token));
        return changes;
    }

    public static List<ChapterLine> Lines(string? before, string? after, CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        // Preserve empty paragraphs and avoid creating millions of objects for pathological line breaks.
        static string[] Split(string? text) => text?.ReplaceLineEndings("\n").Split('\n', 60000) ?? [];
        var a=Split(before); var b=Split(after);
        int i=0, j=0, n=a.Length, m=b.Length;
        var rows = new List<ChapterLine>(Math.Max(n,m));
        void Emit(bool old,bool next)
        {
            if ((rows.Count & 255)==0) token.ThrowIfCancellationRequested();
            rows.Add(new("",old ? i+1 : null,next ? j+1 : null,old ? a[i++] : null,next ? b[j++] : null));
        }
        void Until(int x,int y)
        {
            while (i<x || j<y) Emit(i<x,j<y);
        }
        while (i<n && j<m && a[i]==b[j]) Emit(true,true);
        while (i<n && j<m && a[n-1]==b[m-1]) { n--;m--; }

        // Use an exact longest common subsequence on small changed regions only.
        if (i<n && j<m && (long)(n-i+1)*(m-j+1)<=1_500_000)
        {
            int left=i, top=j;
            var lengths = new int[n-i+1,m-j+1];
            for (int x=n-1;x>=left;x--)
            {
                token.ThrowIfCancellationRequested();
                for(int y=m-1;y>=top;y--)
                    lengths[x-left,y-top]=a[x]==b[y] ? lengths[x-left+1,y-top+1]+1 :
                        Math.Max(lengths[x-left+1,y-top],lengths[x-left,y-top+1]);
            }
            for(int x=left,y=top;x<n && y<m;)
            {
                if (a[x]==b[y]) { Until(x,y); Emit(true,true); x++;y++; }
                else if (lengths[x-left+1,y-top]>=lengths[x-left,y-top+1]) x++;
                else y++;
            }
        }
        else if (i<n && j<m)
        {
            // Monotone paragraph anchors keep large rewrites linear in memory.
            var anchors = new Dictionary<string,Queue<int>>(StringComparer.Ordinal);
            for(int y=j;y<m;y++)
            {
                if (!anchors.TryGetValue(b[y],out var matches)) anchors.Add(b[y],matches=new());
                matches.Enqueue(y);
            }
            for(int x=i;x<n && j<m;x++)
            {
                if (!anchors.TryGetValue(a[x],out var matches)) continue;
                while(matches.Count>0 && matches.Peek()<j) matches.Dequeue();
                if(matches.Count==0) continue;
                Until(x,matches.Dequeue()); Emit(true,true);
            }
        }
        Until(n,m);
        while(i<a.Length) Emit(true,true);
        return rows;
    }

    // Move between two chapter slots without reordering or recreating any notes or references.
    public static bool Move(NovelProject draft, string sourceId, string destinationId, bool after)
    {
        var entries = draft.Entries;
        var slots = Enumerable.Range(0,entries.Count).Where(i=>entries[i].Kind=="chapter").ToArray();
        int old=Array.FindIndex(slots,i=>entries[i].Id==sourceId);
        int to=Array.FindIndex(slots,i=>entries[i].Id==destinationId);
        if(old<0 || to<0 || old==to) return false;
        to += (after ? 1 : 0) - (old < to ? 1 : 0);
        if(old==to) return false;
        var moving = entries[slots[old]];
        int step = Math.Sign(to-old);
        for(int i=old;i!=to;i+=step) entries[slots[i]]=entries[slots[i+step]];
        entries[slots[to]]=moving;
        return true;
    }
}
