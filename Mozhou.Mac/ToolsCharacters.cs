using Avalonia.Controls;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class CharacterTool : ToolWindow
{
    private readonly NovelProject book;
    private readonly TextToolFiles file;
    private Dictionary<string, string> aliases;
    private readonly TextBlock name = Label("", 19), totals = Label(), notice = Label();
    private readonly TextBox names = Input("多个别名用逗号或顿号分隔");
    private readonly ListBox people = List<CharacterCount>(p => Rows("Auto,Auto", Label(p.Name, 16), Label(p.Detail, 13)));
    private readonly ListBox chapters = List<MentionChapter>(c => Rows("Auto,Auto", Label(c.Caption, 16), Label(c.Detail, 13)));
    private readonly Button profile, save, jump;
    internal SearchHit? Destination { get; private set; }
    internal string? CharacterId { get; private set; }
    private CharacterCount? Current => people.SelectedItem as CharacterCount;

    public CharacterTool(NovelProject book, TextToolFiles file) : base("人物出场统计")
    {
        this.book = book;
        this.file = file;
        aliases = TextTools.ParseAliases(file.Text);
        names.MaxLength = 1024;
        profile = Act("查看人设", () => { CharacterId = Current?.Id; Finish(); });
        jump = Act("定位首次提及", () =>
        {
            if (chapters.SelectedItem is not MentionChapter chapter) return;
            Destination = chapter.Hit;
            Finish();
        }, true);
        save = Submit("保存别名", async () =>
        {
            if (Current is not { } person) return;
            var copy = new Dictionary<string, string>(aliases);
            if (string.IsNullOrWhiteSpace(names.Text)) copy.Remove(person.Id); else copy[person.Id] = names.Text.Trim();
            file.Save(TextTools.SerializeAliases(copy));
            aliases = copy;
            await CountAsync();
        });
        var detail = Rows("Auto,Auto,Auto,Auto,*", Columns("*,Auto", name, profile), totals,
            Columns("*,Auto", names, save), notice, chapters);
        LayoutBody(Rows("Auto,*", Label("按姓名和本机别名统计正文提及次数。优先匹配较长名称，提及不一定表示人物实际出场。", 13),
            Columns("225,*", people, detail)), jump, Act("关闭", () => Close()));
        people.SelectionChanged += (_, _) => Present();
        chapters.SelectionChanged += (_, _) => jump.IsEnabled = chapters.SelectedItem != null;
        Opened += async (_, _) => await CountAsync();
    }

    internal Task CountAsync()
    {
        var preferred = Current?.Id;
        var map = aliases;
        people.ItemsSource = null;
        Present();
        return ScanAsync("正在统计…", token => TextTools.Characters(book, map, token), counts =>
        {
            Status.Text = counts.Count == 0 ? "请先在人设中添加人物。" : $"人物　{counts.Count:N0} 位";
            people.ItemsSource = counts;
            if (counts.Count == 0) return;
            people.SelectedItem = counts.Find(c => c.Id == preferred) ?? counts[0];
            people.ScrollIntoView(people.SelectedIndex);
        });
    }

    private void Present()
    {
        var person = Current;
        profile.IsEnabled = names.IsEnabled = save.IsEnabled = person != null;
        name.Text = person?.Name ?? "";
        names.IsUndoEnabled = false;
        names.Text = person == null ? "" : aliases.GetValueOrDefault(person.Id, "");
        names.IsUndoEnabled = true;
        chapters.ItemsSource = person?.Chapters;
        jump.IsEnabled = false;
        if (person == null) { totals.Text = notice.Text = ""; return; }
        totals.Text = person.Total == 0 ? "正文尚未提及" :
            $"{person.Detail}　·　首次第 {person.Chapters[0].Number} 章　·　最近第 {person.Chapters[^1].Number} 章";
        notice.Text = person.Ambiguous.Count == 0 ? "提及章节与各章首次提及的原文" :
            "同名词已排除　" + string.Join("、", person.Ambiguous);
        if (person.Chapters.Count > 0) chapters.SelectedIndex = 0;
    }
}
