using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mozhou.Core;

public sealed record ProofRow(SearchHit Hit, string Suggestion, int Number)
{
    public string Caption => Suggestion.Length == 0 ? $"敏感词　{Hit.Query}" : $"疑似错词　{Hit.Query} → {Suggestion}";
    public string Detail => $"第 {Number} 章　{Hit.Heading}　·　{Hit.Count:N0} 处";
}

public sealed record MentionChapter(int Number, int Count, SearchHit Hit)
{
    public string Caption => $"第 {Number} 章　{Hit.Heading}";
    public string Detail => $"{Count:N0} 次　·　{Hit.Excerpt(0)}";
}

public sealed record CharacterCount(string Id, string Name)
{
    public List<MentionChapter> Chapters { get; } = [];
    public List<string> Ambiguous { get; } = [];
    public int Total => Chapters.Sum(c => c.Count);
    public string Detail => $"{Chapters.Count:N0} 章　·　{Total:N0} 次";
}

public static class TextTools
{
    public const string DefaultRules = """
        身份证号
        银行卡号
        家庭住址
        手机号码
        加微信
        代开发票
        网络赌博
        色情网站
        再接再励=>再接再厉
        迫不急待=>迫不及待
        按步就班=>按部就班
        川流不熄=>川流不息
        不径而走=>不胫而走
        一愁莫展=>一筹莫展
        一如继往=>一如既往
        一鼓足气=>一鼓作气
        变本加利=>变本加厉
        出奇不意=>出其不意
        不可思意=>不可思议
        走头无路=>走投无路
        相形见拙=>相形见绌
        默守成规=>墨守成规
        金碧辉黄=>金碧辉煌
        目不遐接=>目不暇接
        心旷神贻=>心旷神怡
        恍然大误=>恍然大悟
        明查秋毫=>明察秋毫
        气势凶凶=>气势汹汹
        无精打彩=>无精打采
        不可名壮=>不可名状
        自暴自气=>自暴自弃
        穿流不息=>川流不息
        甘败下风=>甘拜下风
        谈笑风声=>谈笑风生
        既往不究=>既往不咎
        直接了当=>直截了当
        悬梁刺骨=>悬梁刺股
        随声附合=>随声附和
        责无旁代=>责无旁贷
        震耳欲龙=>震耳欲聋
        """;

    public static Dictionary<string, string> ParseRules(string text)
    {
        var rules = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(text);
        int line = 0;
        while (reader.ReadLine() is { } raw)
        {
            line++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var fields = raw.Split(["=>", "\t"], StringSplitOptions.TrimEntries);
            if (fields.Length > 2 || fields.Any(f => f.Length is 0 or > 128 || f.Contains('\0')) ||
                fields.Length == 2 && fields[0] == fields[1])
                throw new InvalidDataException($"第 {line} 行格式错误。请填写敏感词或「错词=>建议」，每个词 1–128 字，建议须与原词不同。");
            rules[fields[0]] = fields.Length == 2 ? fields[1] : "";
            if (rules.Count > 4000) throw new InvalidDataException("本机词表最多支持 4,000 个不同的词。");
        }
        return rules;
    }

    public static Dictionary<string, string> ParseAliases(string json)
    {
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (entries == null || entries.Values.Any(v => v == null || v.Length > 1024))
            throw new InvalidDataException("人物别名文件格式错误，每个人物的别名最多共 1,024 字。");
        return entries;
    }

    public static string SerializeAliases(Dictionary<string, string> aliases) => JsonSerializer.Serialize(aliases);

    // Keep a first offset and a counter per result, not a list of every matching position.
    private sealed class Match(string term, int start)
    {
        public int Count;
        public int End;
        public SearchHit Hit(NovelProject book, NovelEntry chapter, bool firstOnly = false) =>
            new(book.Id, chapter.Id, chapter.Kind, chapter.Title, TextPart.Content, chapter.Content,
                term, StringComparison.Ordinal, firstOnly ? 1 : Count, start);
    }

    private sealed class Terms
    {
        private Dictionary<char, Terms>? _children;
        private string? _word;
        public void Add(string word)
        {
            var node = this;
            foreach (char ch in word)
            {
                var children = node._children ??= [];
                if (!children.TryGetValue(ch, out var child)) children[ch] = child = new Terms();
                node = child;
            }
            node._word = word;
        }

        public Dictionary<string, Match> Scan(string text, CancellationToken token, Dictionary<string, CharacterCount?>? owners = null)
        {
            Dictionary<string, Match> results = [];
            void Record(string key, string word, int offset)
            {
                if (!results.TryGetValue(key, out var match)) results[key] = match = new(word, offset);
                if (match.End > offset) return;
                match.Count++;
                match.End = offset + word.Length;
            }
            int nextCheck = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (i >= nextCheck) { token.ThrowIfCancellationRequested(); nextCheck = i + 4096; }
                string? longest = null;
                var node = this;
                for (int j = i; j < text.Length && node._children != null; j++)
                {
                    if (!node._children.TryGetValue(text[j], out node)) break;
                    if (node._word is not { } word) continue;
                    if (owners == null) Record(word, word, i);
                    else longest = word;
                }
                if (longest == null) continue;
                // An ambiguous long name still blocks a shorter name inside it.
                if (owners![longest] is { } owner) Record(owner.Id, longest, i);
                i += longest.Length - 1;
            }
            return results;
        }
    }

    public static List<ProofRow> Proofread(NovelProject book, Dictionary<string, string> rules,
        string? chapterId = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var terms = new Terms();
        foreach (var key in rules.Keys) terms.Add(key);
        List<ProofRow> rows = [];
        int number = 0;
        foreach (var chapter in book.Entries.Where(e => e.Kind == "chapter"))
        {
            number++;
            if (chapterId != null && chapter.Id != chapterId) continue;
            foreach (var (word, match) in terms.Scan(chapter.Content, cancellation))
                rows.Add(new(match.Hit(book, chapter), rules[word], number));
        }
        return rows;
    }

    public static List<CharacterCount> Characters(NovelProject book, Dictionary<string, string> aliases,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var people = book.Entries.Where(e => e.Kind == "character")
            .Select(e => new CharacterCount(e.Id, e.Title.Trim())).ToDictionary(p => p.Id);
        var terms = new Terms();
        Dictionary<string, CharacterCount?> owners = [];
        foreach (var person in people.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            var names = aliases.GetValueOrDefault(person.Id, "").Split([',', '，', '、', ';', '；', '\r', '\n'],
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            foreach (var name in names.Append(person.Name).Distinct())
            {
                if (name.Length == 0) continue;
                if (owners.TryGetValue(name, out var previous))
                {
                    previous?.Ambiguous.Add(name);
                    person.Ambiguous.Add(name);
                    owners[name] = null;
                }
                else { owners.Add(name, person); terms.Add(name); }
            }
        }
        int number = 0;
        foreach (var chapter in book.Entries.Where(e => e.Kind == "chapter"))
        {
            number++;
            foreach (var (id, match) in terms.Scan(chapter.Content, cancellation, owners))
                people[id].Chapters.Add(new(number, match.Count, match.Hit(book, chapter, true)));
        }
        return people.Values.ToList();
    }
}

// Kept separately from manuscript data so running a check never modifies a project.
public sealed class TextToolFiles
{
    private const int MaximumBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _path;
    private string? _original;
    public string Text { get; private set; }

    public static TextToolFiles Rules(string root) => new(Path.Combine(root, "Proofreading.txt"), TextTools.DefaultRules);
    public static TextToolFiles Aliases(string root, string bookId) =>
        new(Path.Combine(root, "Characters", Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(bookId))) + ".json"), "{}");

    private TextToolFiles(string path, string fallback)
    {
        _path = path;
        _original = File.Exists(path) ? ReadText(path) : null;
        Text = _original ?? fallback;
    }

    public static string ReadText(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaximumBytes) throw new InvalidDataException("文件过大，请使用 1 MB 以内的 UTF-8 文本。");
        using var reader = new StreamReader(stream, Utf8, false);
        return reader.ReadToEnd().TrimStart('\uFEFF');
    }

    public void Save(string text)
    {
        if (Utf8.GetByteCount(text) > MaximumBytes) throw new InvalidDataException("文件不能超过 1 MB。");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var guard = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
            1, FileOptions.DeleteOnClose);
        if ((File.Exists(_path) ? ReadText(_path) : null) != _original)
            throw new ConflictException("本地文件已在别处更新，请重新打开工具后编辑。");
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text, Utf8);
            File.Move(temp, _path, true);
            _original = Text = text;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
