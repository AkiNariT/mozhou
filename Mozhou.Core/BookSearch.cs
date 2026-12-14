namespace Mozhou.Core;

public enum SearchArea { Prose, All, Chapters, Notes }
public enum TextPart { Content, Title, Group, Tags, Summary, BookTitle, Description, Label, RelationNote }

// One row per matching field. Even a million matches in one chapter need just one row.
public sealed class SearchHit
{
    internal SearchHit(string bookId, string id, string kind, string heading, TextPart field, string text,
        string query, StringComparison comparison, int count, int first)
    {
        BookId = bookId; Id = id; Kind = kind; Heading = heading; Field = field;
        Text = text; Query = query; Comparison = comparison; Count = count; First = first;
    }
    internal string BookId { get; }
    public string Id { get; }
    public string Kind { get; }
    public string Heading { get; }
    public TextPart Field { get; }
    public string Text { get; }
    public string Query { get; }
    public StringComparison Comparison { get; }
    public int Count { get; }
    public int First { get; }

    public int Position(int index)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        var pos = First;
        for (int i = 0; i < index; i++) pos = Text.IndexOf(Query, pos + Query.Length, Comparison);
        return pos;
    }

    public string Excerpt(int index, string? replaceWith = null)
    {
        int pos = Position(index);
        int start = Math.Max(pos - 24, 0), end = Math.Min(Text.Length, pos + Query.Length + 40);
        if (char.IsLowSurrogate(Text[start]) && start > 0) start--;
        if (end < Text.Length && char.IsLowSurrogate(Text[end])) end++;
        string match = replaceWith ?? Text.Substring(pos, Query.Length);
        if (match.Length > 80) match = match[..(char.IsHighSurrogate(match[79]) ? 79 : 80)] + "…";
        return ((start == 0 ? "" : "…") + Text[start..pos] + "【" + match + "】" +
            Text[(pos + Query.Length)..end] + (end == Text.Length ? "" : "…")).Replace('\r',' ').Replace('\n',' ');
    }
}

public static class BookSearch
{
    public static List<SearchHit> Find(NovelProject book, string query, SearchArea scope, bool matchCase,
        CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(query);
        var result = new List<SearchHit>();
        var compare = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        void Add(string id, string kind, string heading, TextPart field, string text)
        {
            cancellation.ThrowIfCancellationRequested();
            int pos = text.IndexOf(query, compare);
            if (pos < 0) return;
            int first = pos, count = 0;
            while (pos >= 0)
            {
                if ((++count & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                pos = text.IndexOf(query, pos + query.Length, compare);
            }
            result.Add(new(book.Id, id, kind, heading, field, text, query, compare, count, first));
        }
        if (scope == SearchArea.All)
        {
            Add(book.Id, "book", book.Title, TextPart.BookTitle, book.Title);
            Add(book.Id, "book", book.Title, TextPart.Description, book.Description);
        }
        foreach (var item in book.Entries)
        {
            if (item.Kind == "chapter" ? scope == SearchArea.Notes : scope is SearchArea.Prose or SearchArea.Chapters) continue;
            if (item.Kind is not ("chapter" or "character" or "world" or "outline" or "note" or "memory" or "timeline" or "foreshadow")) continue;
            void Field(TextPart field, string text) => Add(item.Id, item.Kind, item.Title, field, text);
            Field(TextPart.Content, item.Content);
            if (scope == SearchArea.Prose) continue;
            Field(TextPart.Title, item.Title); Field(TextPart.Group, item.Group); Field(TextPart.Tags, item.Tags);
            if (item.Kind is not ("timeline" or "foreshadow")) Field(TextPart.Summary, item.Summary);
        }
        if (scope is SearchArea.All or SearchArea.Notes)
            foreach (var edge in book.Relations)
            {
                Add(edge.Id, "relation", edge.Label, TextPart.Label, edge.Label);
                Add(edge.Id, "relation", edge.Label, TextPart.RelationNote, edge.Note);
            }
        return result;
    }

    public static NovelProject Replace(NovelProject original, IReadOnlyList<SearchHit> hits, string replacement, int? singleIndex = null)
    {
        if (hits.Count == 0 || singleIndex != null && hits.Count != 1) throw new ArgumentException("请选择要替换的匹配项。");
        long growth = 0;
        foreach (var h in hits)
        {
            growth += (long)Math.Max(0, replacement.Length - h.Query.Length) * (singleIndex == null ? h.Count : 1);
            if (growth > SingleFileDocument.MaximumJsonBytes)
                throw new InvalidDataException("一次替换会产生过多文字，请缩小范围或缩短替换内容。");
        }
        return Transform(original, hits, h => h.Text, h =>
        {
            if (singleIndex is not int i) return h.Text.Replace(h.Query, replacement, h.Comparison);
            var pos = h.Position(i);
            return string.Concat(h.Text.AsSpan(0, pos), replacement, h.Text.AsSpan(pos + h.Query.Length));
        });
    }

    // Keep only the old and new values of changed fields, not two entire versions of the novel.
    public sealed class UndoStep
    {
        private readonly Dictionary<SearchHit, string> appliedValues = [];
        public int FieldCount => appliedValues.Count;

        public UndoStep(NovelProject applied, IReadOnlyList<SearchHit> hits)
        {
            var fields = new Fields(applied);
            foreach (var hit in hits)
            {
                var text = fields.Get(hit);
                if (text != hit.Text) appliedValues.Add(hit, text);
            }
        }

        public NovelProject Apply(NovelProject current) =>
            Transform(current, appliedValues.Keys, hit => appliedValues[hit], hit => hit.Text);
    }

    private static NovelProject Transform(NovelProject source, IEnumerable<SearchHit> hits,
        Func<SearchHit,string> expected, Func<SearchHit,string> replacement)
    {
        var result = source.CreateSaveSnapshot();
        var fields = new Fields(result);
        foreach (var hit in hits)
        {
            if (fields.Get(hit) != expected(hit)) throw Conflict();
            var text = replacement(hit);
            if (text != fields.Get(hit)) fields.Set(hit,text);
        }
        return result;
    }

    private static ConflictException Conflict() => new("匹配的内容已经变化。为保留新修改，未执行操作，请重新查找。");

    // Whitelist editable text. Never search or rewrite IDs, image paths or story links.
    private sealed class Fields(NovelProject book)
    {
        private readonly Dictionary<string,NovelEntry> entries = book.Entries.ToDictionary(e=>e.Id);
        private readonly Dictionary<string,CharacterRelation> relations = book.Relations.ToDictionary(r=>r.Id);
        internal string Get(SearchHit h)
        {
            if (book.Id != h.BookId) throw Conflict();
            if (h.Kind == "book") return h.Field == TextPart.BookTitle ? book.Title : book.Description;
            if (h.Kind == "relation")
            {
                if (!relations.TryGetValue(h.Id, out var edge)) throw Conflict();
                return h.Field == TextPart.Label ? edge.Label : edge.Note;
            }
            if (!entries.TryGetValue(h.Id, out var entry) || entry.Kind != h.Kind) throw Conflict();
            return h.Field switch
            {
                TextPart.Title => entry.Title, TextPart.Content => entry.Content, TextPart.Group => entry.Group,
                TextPart.Tags => entry.Tags, TextPart.Summary => entry.Summary, _ => throw Conflict()
            };
        }
        internal void Set(SearchHit h, string value)
        {
            if (string.IsNullOrWhiteSpace(value) && h.Field is TextPart.BookTitle or TextPart.Label or TextPart.Title)
                throw new InvalidDataException("书名、条目标题和关系名称不能被替换为空，请取消勾选相关项。");
            switch (h.Field)
            {
                case TextPart.BookTitle: book.Title = value; return;
                case TextPart.Description: book.Description = value; return;
                case TextPart.Label: relations[h.Id].Label = value; return;
                case TextPart.RelationNote: relations[h.Id].Note = value; return;
            }
            var entry = entries[h.Id];
            switch (h.Field)
            {
                case TextPart.Content: entry.Content = value; break;
                case TextPart.Title: entry.Title = value; break;
                case TextPart.Group: entry.Group = value; break;
                case TextPart.Tags: entry.Tags = value; break;
                case TextPart.Summary: entry.Summary = value; break;
                default: throw Conflict();
            }
            entry.UpdatedAt = DateTimeOffset.Now;
        }
    }
}
