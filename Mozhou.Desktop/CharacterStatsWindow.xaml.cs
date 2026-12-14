using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class CharacterStatsWindow : Window
{
    private readonly NovelProject _book;
    private readonly TextToolFiles _file;
    private Dictionary<string, string> _aliases;
    private CancellationTokenSource? _scan;
    internal SearchHit? Destination { get; private set; }
    internal string? CharacterId { get; private set; }

    internal CharacterStatsWindow(NovelProject book, TextToolFiles aliases)
    {
        InitializeComponent();
        _book = book; _file = aliases;
        _aliases = TextTools.ParseAliases(aliases.Text);
        Chapters.SelectionChanged += (_, _) => Jump.IsEnabled = Chapters.SelectedItem != null;
        Loaded += async (_, _) => await ScanAsync();
        Closed += (_, _) => _scan?.Cancel();
    }

    internal async Task ScanAsync()
    {
        _scan?.Cancel();
        using var job = _scan = new CancellationTokenSource();
        string? selected = (People.SelectedItem as CharacterCount)?.Id;
        var aliases = _aliases;
        People.ItemsSource = null;
        Profile.IsEnabled = Save.IsEnabled = Aliases.IsEnabled = Jump.IsEnabled = false;
        Summary.Text = "正在统计…";
        List<CharacterCount>? people = null;
        string? error = null;
        try { people = await Task.Run(() => TextTools.Characters(_book, aliases, job.Token)).ConfigureAwait(false); }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) { error = ex.Message; }
        await Dispatcher.InvokeAsync(() =>
        {
            if (_scan != job) return;
            _scan = null;
            if (job.IsCancellationRequested) return;
            if (people == null || people.Count == 0)
            {
                Summary.Text = error ?? "请先在人设中添加人物。";
                return;
            }
            Summary.Text = $"人物　{people.Count:N0} 位";
            People.ItemsSource = people;
            People.SelectedItem = people.Find(p => p.Id == selected) ?? people[0];
            People.ScrollIntoView(People.SelectedItem);
        });
    }

    private void PersonChanged(object sender, SelectionChangedEventArgs e)
    {
        var person = People.SelectedItem as CharacterCount;
        Profile.IsEnabled = Save.IsEnabled = Aliases.IsEnabled = person != null;
        Person.Text = person?.Name ?? "";
        Aliases.Text = person == null ? "" : _aliases.GetValueOrDefault(person.Id, "");
        Chapters.ItemsSource = person?.Chapters;
        if (person == null) { Totals.Text = Notice.Text = ""; return; }
        Totals.Text = person.Total == 0 ? "正文尚未提及" :
            $"{person.Detail}　·　首次第 {person.Chapters[0].Number} 章　·　最近第 {person.Chapters[^1].Number} 章";
        Notice.Text = person.Ambiguous.Count > 0
            ? "以下名称与其他人物重复，已排除：" + string.Join("、", person.Ambiguous)
            : "提及章节与各章首次提及的原文";
        if (person.Chapters.Count > 0) Chapters.SelectedIndex = 0;
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        try { await SaveAliasesAsync(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "未保存别名"); }
    }

    internal async Task SaveAliasesAsync()
    {
        if (People.SelectedItem is not CharacterCount person) return;
        var next = new Dictionary<string, string>(_aliases);
        if (string.IsNullOrWhiteSpace(Aliases.Text)) next.Remove(person.Id);
        else next[person.Id] = Aliases.Text.Trim();
        _file.Save(TextTools.SerializeAliases(next));
        _aliases = next;
        await ScanAsync();
    }

    private void JumpClick(object sender, RoutedEventArgs e)
    {
        if (Chapters.SelectedItem is not MentionChapter chapter) return;
        Destination = chapter.Hit;
        DialogResult = true;
    }

    private void ProfileClick(object sender, RoutedEventArgs e)
    {
        if (People.SelectedItem is not CharacterCount person) return;
        CharacterId = person.Id;
        DialogResult = true;
    }
}
