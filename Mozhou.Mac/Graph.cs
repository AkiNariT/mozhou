using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private async Task OpenGraph()
    {
        try
        {
            if (!InBook || !await FlushAsync()) return;
            var project = _project;
            var people = project.Entries.Where(p => p.Kind == "character").ToArray();
            var view = new GraphCanvas();
            var focus = new ComboBox
            {
                ItemsSource = new object[] { "全部人物" }.Concat(people).ToArray(),
                SelectedIndex = 0, Width = 164
            };
            var window = new Window
            {
                Title = "人物关系 · " + project.Title, Width = 1000, Height = 710,
                MinWidth = 630, MinHeight = 400, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            NovelEntry? destination = null;
            void Draw() => view.Draw(project, (focus.SelectedItem as NovelEntry)?.Id);
            async Task Commit()
            {
                if (!ReferenceEquals(_project, project)) return;
                Changed();
                Draw();
                await FlushAsync();
            }
            async Task Edit(CharacterRelation? edge)
            {
                try
                {
                    if (people.Length < 2)
                    {
                        await Ui.Message(window, "先新建至少两个人物，再为他们建立关系。");
                        return;
                    }
                    var start = focus.SelectedItem as NovelEntry ?? (_entry?.Kind == "character" ? _entry : null) ?? people[0];
                    if (await EditGraphEdge(window, project, people, start, edge)) await Commit();
                }
                catch (Exception error) { await Ui.Message(window, error.Message); }
            }
            view.Changed += () => { if (ReferenceEquals(project, _project)) Changed(); };
            view.OpenPerson += person => { destination = person; window.Close(); };
            view.EditRelation += async edge => await Edit(edge);
            focus.SelectionChanged += (_, _) => Draw();
            var arrange = Ui.Button("自动排列", async () =>
            {
                try
                {
                    if (people.Length == 0) return;
                    ArrangePeople(people);
                    await Commit();
                }
                catch (Exception error) { await Ui.Message(window, error.Message); }
            });
            var tools = Ui.Row(focus, Ui.Button("建立关系", async () => await Edit(null)), arrange);
            var close = Ui.Button("关闭", window.Close);
            close.IsCancel = true;
            DockPanel.SetDock(close, Dock.Right);
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Children = { close, tools } };
            var hint = new TextBlock
            {
                Text = "拖动卡片调整位置 · 双击卡片打开档案 · 点击关系标签编辑",
                FontSize = 12, Opacity = .75, Margin = new Thickness(0, 12, 0, 0)
            };
            DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(hint, Dock.Bottom);
            window.Content = new DockPanel { Margin = new Thickness(20), Children = { top, hint, view } };
            window.Opened += (_, _) => Draw();
            window.Closed += (_, _) => view.ClearBook();
            await window.ShowDialog(this);
            if (!ReferenceEquals(project, _project)) return;
            if (await FlushAsync() && destination != null) Navigate(destination);
        }
        catch (Exception error) { await Ui.Message(this, error.Message); }
    }

    internal static void ArrangePeople(IReadOnlyList<NovelEntry> people)
    {
        int columns = Math.Max(3, (int)Math.Ceiling(Math.Sqrt(people.Count * 1.35)));
        double rx = Math.Max(210, people.Count * 38), ry = Math.Max(155, people.Count * 25);
        for (int i = 0; i < people.Count; i++)
        {
            var person = people[i];
            if (people.Count <= 8)
            {
                double angle = -Math.PI / 2 + i * Math.PI * 2 / people.Count;
                person.X = Math.Round(60 + rx + Math.Cos(angle) * rx);
                person.Y = Math.Round(60 + ry + Math.Sin(angle) * ry);
            }
            else
            {
                person.X = 60 + i % columns * 250;
                person.Y = 60 + i / columns * 180;
            }
            person.UpdatedAt = DateTimeOffset.Now;
        }
    }

    private static async Task<bool> EditGraphEdge(Window owner, NovelProject project, NovelEntry[] people,
        NovelEntry start, CharacterRelation? existing)
    {
        var dialog = new Window
        {
            Title = existing == null ? "建立人物关系" : "编辑人物关系",
            Width = 490, Height = 510, MinWidth = 415, MinHeight = 330,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        ComboBox Choice(string? id, NovelEntry fallback) => new()
        {
            ItemsSource = people, SelectedItem = people.FirstOrDefault(p => p.Id == id) ?? fallback,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var from = Choice(existing?.FromId, start);
        var to = Choice(existing?.ToId, people.First(p => p.Id != start.Id));
        var name = new TextBox { Text = existing?.Label ?? "相识", Watermark = "例如 信任、师徒、暗恋、怀疑" };
        var note = new TextBox { Text = existing?.Note, AcceptsReturn = true, Height = 90, TextWrapping = TextWrapping.Wrap };
        var fields = Ui.Column(new TextBlock { Text = "关系起点" }, from, new TextBlock { Text = "关系指向" }, to,
            new TextBlock { Text = "关系名称" }, name, new TextBlock { Text = "关系说明 / 发生章节" }, note);
        var cancel = Ui.Button("取消", () => dialog.Close(false)); cancel.IsCancel = true;
        var actions = Ui.Row();
        if (existing != null)
        {
            actions.Children.Add(Ui.Button("删除关系", async () =>
            {
                if (!await Ui.Confirm(dialog, "删除这条关系？人物档案会保留。")) return;
                project.Relations.Remove(existing);
                dialog.Close(true);
            }));
        }
        actions.Children.Add(cancel);
        actions.Children.Add(Ui.Button("保存关系", async () =>
        {
            if (from.SelectedItem is not NovelEntry a || to.SelectedItem is not NovelEntry b ||
                a.Id == b.Id || string.IsNullOrWhiteSpace(name.Text))
            {
                await Ui.Message(dialog, "请选择两个不同的人物，并填写关系名称。");
                return;
            }
            var edge = existing ?? new CharacterRelation();
            edge.FromId = a.Id; edge.ToId = b.Id; edge.Label = name.Text.Trim(); edge.Note = note.Text ?? "";
            if (existing == null) project.Relations.Add(edge);
            dialog.Close(true);
        }));
        actions.Margin = new Thickness(0, 14, 0, 0);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(actions, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(22), Children = { actions, new ScrollViewer { Content = fields } } };
        return await dialog.ShowDialog<bool>(owner);
    }
}
