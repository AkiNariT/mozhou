namespace Mozhou.Core;

public sealed record DeskReference(string Id, string Label, string Text)
{
    public override string ToString() => Label;

    public static List<DeskReference> List(NovelProject project, string query)
    {
        string filter = query.Trim();
        var choices = new List<DeskReference>();
        foreach (var (key, group) in Kinds)
            foreach (var item in project.Entries.Where(e => e.Kind == key))
            {
                var label = $"{group} · {item.Title}";
                if (filter.Length > 0 && !label.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !item.Tags.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                choices.Add(new(item.Id, label, item.Content));
            }
        return choices;
    }

    private static readonly (string,string)[] Kinds = [
        ("character","人设"), ("outline","大纲"), ("world","世界观"), ("note","灵感"),
        ("memory","记忆"), ("chapter","正文"), ("timeline","事件"), ("foreshadow","伏笔")];
}
