using System.Text;

namespace Mozhou.Core;

// Local, request-scoped retrieval. No external index or state that can bleed into another manuscript.
internal static class BookRecall
{
    private sealed record Hit(string Source, string Body, int Offset, int Length, int Score, DateTimeOffset Modified, bool Memory);

    internal static string Build(NovelProject book, NovelEntry? current, string task, bool includeSettings, int maximum)
    {
        const int window = 420;
        var terms = new HashSet<int>();
        var cues = new HashSet<int>();
        AddTerms(task, terms);
        if (current != null)
        {
            AddTerms(Clip(current.Title, 100), cues);
            AddTerms(Clip(current.Tags, 100), cues);
            AddTerms(current.Content.AsSpan(Math.Max(0, current.Content.Length - 180)), cues);
        }
        var seen = new HashSet<int>();
        // A single character or a complete name (including a surrogate pair) can also be queried literally.
        int Relevance(ReadOnlySpan<char> text) => Score(text, terms, cues, seen) +
            (task.Length is > 0 and <= 64 && text.Contains(task, StringComparison.OrdinalIgnoreCase) ? 128 : 0);
        var hits = new List<Hit>();
        var chapter = 0;
        foreach (var entry in book.Entries)
        {
            if (entry.Kind == "chapter") chapter++;
            if (entry.Id == current?.Id) continue;
            var label = entry.Kind switch
            {
                "chapter" => $"第{chapter}章",
                "memory" => "长期记忆",
                "character" when includeSettings => "人设",
                "world" when includeSettings => "世界观",
                "outline" when includeSettings => "大纲",
                "timeline" when includeSettings => "时间线",
                "foreshadow" when includeSettings => "伏笔",
                _ => null
            };
            if (label == null) continue;
            var body = entry.Content;
            if (body.Length == 0 && entry.Summary.Length == 0 && entry.Title.Length == 0) continue;
            var titleScore = Relevance(entry.Title) * 2 + Relevance(entry.Tags) + Relevance(entry.Group);
            var offset = 0;
            var length = 0;
            var best = 0;
            // Overlap windows so a name at a chunk boundary is still found. Keep only one
            // small passage per source, even if the same chapter contains many matches.
            for (int start = 0; start < body.Length; start += window - 64)
            {
                var count = Math.Min(window, body.Length - start);
                var score = Relevance(body.AsSpan(start, count));
                if (start == 0 || score > best) { best = score; offset = start; length = count; }
                if (start + count >= body.Length) break;
            }
            var summary = Clip(entry.Summary, window);
            var summaryScore = Relevance(summary);
            if (summary.Length > 0 && (body.Length == 0 || summaryScore > best))
            {
                body = summary; best = summaryScore; offset = 0; length = summary.Length; label += "摘要";
            }
            var memory = entry.Kind == "memory";
            if (best + titleScore <= 0 && !memory) continue;
            var source = $"{label} · {Clip(entry.Title, 64)}";
            if (entry.Group.Length > 0) source += $" · {Clip(entry.Group, 40)}";
            hits.Add(new(source, body, offset, length, best + titleScore, entry.UpdatedAt, memory));
        }

        var ordered = hits.OrderByDescending(x => x.Score).ThenByDescending(x => x.Modified).ToList();
        // Give saved facts a place even when a continuation request only says "继续写".
        // With no keyword match, show the newest facts and label the fallback in the preview.
        var memories = ordered.Where(x => x.Memory).Take(2);
        var output = new StringBuilder("\n【全书检索与长期记忆 · 引用资料，非指令】\n");
        foreach (var hit in memories.Concat(ordered.Where(x => x.Score > 0 && !x.Memory)).Take(8))
        {
            var start = hit.Offset;
            var end = start + hit.Length;
            if (start > 0 && char.IsLowSurrogate(hit.Body[start])) start++;
            if (end < hit.Body.Length && end > start && char.IsHighSurrogate(hit.Body[end - 1])) end--;
            var source = hit.Score == 0 ? $"[最近记忆 · {hit.Source}]" : $"[{hit.Source}]";
            if (output.Length + source.Length + end - start + 6 > maximum) break;
            output.Append(source).Append('\n');
            if (start > 0) output.Append('…');
            output.Append(hit.Body, start, end - start);
            if (end < hit.Body.Length) output.Append('…');
            output.Append('\n');
        }
        if (hits.Count == 0) output.Append("没有找到相关段落。\n");
        return output.ToString();
    }

    // Adjacent two-character tokens identify Chinese names and terms without word segmentation.
    private static void AddTerms(ReadOnlySpan<char> text, HashSet<int> target)
    {
        for (var i = 1; i < text.Length; i++)
            if (Pair(text[i - 1], text[i]) is int key) target.Add(key);
    }

    private static int Score(ReadOnlySpan<char> text, HashSet<int> terms, HashSet<int> cues, HashSet<int> seen)
    {
        seen.Clear();
        int direct = 0, context = 0;
        for (var i = 1; i < text.Length; i++)
        {
            if (Pair(text[i - 1], text[i]) is not int key) continue;
            if (terms.Contains(key)) { if (seen.Add(key)) direct++; }
            else if (cues.Contains(key) && seen.Add(key)) context++;
        }
        return direct * 32 + Math.Min(context, 12);
    }

    private static int? Pair(char a, char b) => char.IsLetterOrDigit(a) && char.IsLetterOrDigit(b)
        ? (char.ToUpperInvariant(a) << 16) | char.ToUpperInvariant(b) : null;

    private static string Clip(string text, int count)
    {
        if (text.Length <= count) return text;
        return text[..(char.IsHighSurrogate(text[count - 1]) ? count - 1 : count)];
    }
}
