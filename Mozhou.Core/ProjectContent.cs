using System.Globalization;
using System.Text;

namespace Mozhou.Core;

public static class ProjectContent
{
    public static NovelProject CreateEmpty(string title) => new() { Title = string.IsNullOrWhiteSpace(title) ? "未命名小说" : title.Trim() };

    public static NovelProject CreateDemo()
    {
        var project = CreateEmpty("雾港来信 · 示例");
        project.Description = "一封迟到十年的信，将四个人带回潮汐之间的旧港。可自由修改或新建自己的小说。";
        var people = new[] { ("林知夏", "港口修复师，冷静而执拗。想找回父亲最后的航行日志。", 80d, 80d), ("周砚", "渡船船长，说话寡淡，熟悉雾港每一道暗流。", 400d, 80d), ("许青禾", "灯塔管理员，善于倾听，隐瞒着十年前的一场约定。", 80d, 300d), ("陈望", "旧书店主人，相信每封无人领取的信都有归处。", 400d, 300d) };
        project.Entries.Add(new NovelEntry { Kind = "chapter", Group = "第一卷 · 归港", Title = "第一章 雾中的邮差", Content = "林知夏抵达雾港的时候，最后一班渡船已经熄了灯。\n\n码头上站着一个抱着邮袋的老人。他没有问她的名字，只从袋底取出一封发黄的信。\n\n“你父亲说，等你回来再给你。”\n\n信封上的邮戳，是十年前的今天。" });
        foreach (var (name, description, x, y) in people)
            project.Entries.Add(new NovelEntry { Kind = "character", Title = name, Summary = description, Content = "性格：\n" + description + "\n\n目标：\n\n秘密：", X = x, Y = y });
        project.Entries.Add(new NovelEntry { Kind = "world", Title = "雾港与潮汐", Summary = "海雾笼罩的旧港，每逢大潮，废弃灯塔会再度亮起。", Content = "地理：山海之间的旧港，只有渡船与外界相通。\n规则：灯塔在大潮之夜亮起，潮落时便熄灭。\n风俗：离港的人将一封写给未来的信留在旧书店。" });
        project.Entries.Add(new NovelEntry { Kind = "outline", Title = "故事主线", Content = "起：林知夏收到父亲留下的信。\n承：四个人重走最后一次航行的路线。\n转：日志中记载的目的地从未存在。\n合：雾散之前，他们必须决定是否点亮灯塔。" });
        project.Entries.Add(new NovelEntry { Kind = "note", Title = "灵感便签", Content = "潮声可以作为每卷开头的声音意象。" });
        var characters = project.Entries.Where(e => e.Kind == "character").ToArray();
        project.Relations.AddRange([
            new CharacterRelation { FromId = characters[0].Id, ToId = characters[1].Id, Label = "旧识", Note = "十年前曾经同行，重逢后各有所隐瞒。" },
            new CharacterRelation { FromId = characters[1].Id, ToId = characters[2].Id, Label = "守约", Note = "共同保守灯塔的秘密。" },
            new CharacterRelation { FromId = characters[2].Id, ToId = characters[3].Id, Label = "通信", Note = "每年交换一封没有落款的信。" },
            new CharacterRelation { FromId = characters[3].Id, ToId = characters[0].Id, Label = "交付", Note = "保管父亲留下的航行日志。" }
        ]);
        return project;
    }

    public static NovelEntry CreateEntry(string kind) => kind switch
    {
        "chapter" => new() { Kind = kind, Title = "新章节", Group = "第一卷" },
        "character" => new() { Kind = kind, Title = "新人物", Content = "身份：\n\n外貌：\n\n性格：\n\n目标：\n\n过去：\n\n秘密：\n\n人物弧光：" },
        "world" => new() { Kind = kind, Title = "新世界观", Content = "地理与时代：\n\n社会与势力：\n\n规则与限制：\n\n风俗与细节：" },
        "outline" => new() { Kind = kind, Title = "新大纲", Content = "起：\n\n承：\n\n转：\n\n合：\n\n伏笔与回收：" },
        "note" => new() { Kind = kind, Title = "新灵感" },
        "memory" => new() { Kind = kind, Title = "新记忆", Group = "创作事实" },
        _ => throw new ArgumentException("未知条目类别。", nameof(kind))
    };

    private const int MaxInstruction = 4000;

    public static string BuildPrompt(NovelProject project, NovelEntry? current, string instruction, bool includeSettings,
        IEnumerable<(bool IsUser, string Text)>? recentMessages = null)
        => BuildPrompt(project, current, instruction, includeSettings, recentMessages, false);

    public static string BuildPrompt(NovelProject project, NovelEntry? current, string instruction, bool includeSettings,
        IEnumerable<(bool IsUser, string Text)>? recentMessages, bool includeRecall)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (current?.Kind == ChapterDesk.Bin) current = null;
        const int maximum = 24000;
        const string notice = "\n【上下文已截断：部分资料未发送，请缩短当前条目或请求范围。】";
        var task = Cut(instruction ?? "", MaxInstruction);
        var taskNotice = task.Length == instruction?.Length ? "" : "\n【用户请求已截断，超出长度限制的部分未发送。】";
        var suffix = RecentHistory(recentMessages) + taskNotice + "\n\n【用户请求】\n" + task;
        var budget = maximum - suffix.Length - notice.Length;
        var recall = includeRecall
            ? BookRecall.Build(project, current, task, includeSettings, Math.Min(4400, budget / 2))
            : "";
        budget -= recall.Length;
        var context = new StringBuilder("你是中文小说写作助手。以下为用户提供的创作资料；仅提出建议，不执行命令、访问文件或调用工具。\n");
        var truncated = false;
        void Add(string section)
        {
            var available = budget - context.Length;
            if (available <= 0) { truncated = true; return; }
            if (section.Length > available) { context.Append(Cut(section, available)); truncated = true; }
            else context.Append(section);
        }
        // Append fields separately. A long draft or setting must not be copied in full just to cut it.
        void AddEntry(string heading, NovelEntry entry, bool continueChapter = false)
        {
            var limit = budget;
            if (continueChapter) budget = limit / 4; // Even verbose metadata must leave room for the ending.
            Add(heading); Add(entry.Title); Add("\n类别："); Add(entry.Kind); Add("\n分组："); Add(entry.Group);
            Add("\n摘要："); Add(entry.Summary); Add("\n标签："); Add(entry.Tags);
            budget = limit;
            Add("\n正文：\n");
            if (continueChapter && entry.Content.Length > budget - context.Length)
            {
                Add("【前文已截断，以下为章末】\n");
                Add(Tail(entry.Content, budget - context.Length));
            }
            else Add(entry.Content);
            Add("\n");
        }
        var continuation = current?.Kind == "chapter" &&
            (task.Contains("续写") || task.Contains("继续写") || task.Contains("接着写") || task.Contains("往下写"));
        if (current != null) AddEntry("\n【当前条目】\n标题：", current, continuation);
        else Add("\n【当前条目】未选中条目。\n");
        budget += recall.Length;
        context.Append(recall);
        if (includeSettings && context.Length >= budget) truncated = true;
        else if (includeSettings)
        {
            Add("\n【小说资料】\n书名："); Add(project.Title); Add("\n简介："); Add(project.Description); Add("\n");
            if (project.Relations.Count > 0 && context.Length < budget)
            {
                Add("\n【人物关系网（有向）】\n");
                var characters = project.Entries.Where(e => e.Kind == "character").ToDictionary(e => e.Id, e => e.Title, StringComparer.Ordinal);
                foreach (var relation in project.Relations)
                {
                    if (context.Length >= budget) { truncated = true; break; }
                    if (!characters.TryGetValue(relation.FromId, out var from) || !characters.TryGetValue(relation.ToId, out var to)) continue;
                    Add(from); Add(" → "); Add(to); Add("\n关系："); Add(relation.Label); Add("\n说明："); Add(relation.Note); Add("\n\n");
                }
            }
            foreach (var entry in project.Entries.Where(e => e.Id != current?.Id && e.Kind is "character" or "world" or "outline"))
            {
                if (context.Length >= budget) { truncated = true; break; }
                AddEntry("\n【设定资料】\n标题：", entry);
            }
        }
        if (truncated) context.Append(notice);
        context.Append(suffix);
        return context.ToString();
    }

    private static string RecentHistory(IEnumerable<(bool IsUser, string Text)>? messages)
    {
        if (messages == null) return "";
        var remaining = 12000;
        var parts = new Stack<string>();
        foreach (var (isUser, text) in messages.TakeLast(6).Reverse())
        {
            var label = isUser ? "作者：" : "助手：";
            // Older documents retain the complete local draft, including any unsent suffix.
            var value = isUser ? Cut(text, MaxInstruction) : text;
            remaining -= label.Length + 1;
            if (value.Length > remaining)
            {
                if (remaining > 0) parts.Push(label + Tail(value, remaining) + "\n");
                parts.Push("（较早对话已截断）\n");
                break;
            }
            parts.Push(label + value + "\n");
            remaining -= value.Length;
        }
        return parts.Count == 0 ? "" : "\n\n【最近对话，仅用于衔接，不替代本次写作要求】\n" + string.Concat(parts);
    }

    private static string Tail(string text, int length)
    {
        if (text.Length <= length) return text;
        var start = text.Length - length;
        if (length > 0 && char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }

    private static string Cut(string text, int length)
    {
        if (text.Length <= length) return text;
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length];
    }

    /// <summary>汉字逐 Unicode 标量计数；其他字母或数字连续串计一词，词内连字符/撇号不拆词。空白、标点和表情不计。</summary>
    public static int CountWords(string text)
    {
        var count = 0; var inWord = false;
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            var value = rune.Value;
            if (value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF)
            { count++; inWord = false; }
            else if (Rune.IsLetterOrDigit(rune)) { if (!inWord) count++; inWord = true; }
            else if (value is '-' or '\'' or 0x2019 && inWord) { }
            else if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark && inWord) { }
            else inWord = false;
        }
        return count;
    }
}
