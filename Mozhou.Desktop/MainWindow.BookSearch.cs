using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;
public partial class MainWindow
{
    private BookSearch.UndoStep? _replacementUndo;

    private void FindBookClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        string selected = ContentBox.SelectionLength is > 0 and <= 4096 && _section != "graph" ? ContentBox.SelectedText : "";
        if (selected.Contains('\n') || selected.Contains('\r')) selected = "";
        var window = new BookSearchWindow(_project.CreateSaveSnapshot(), selected) { Owner = this, Icon = Icon };
        if (window.ShowDialog() != true) return;
        if (window.Destination is SearchHit hit) { RevealHit(hit, window.Occurrence); return; }
        if (window.Chosen.Count == 0) return;
        try
        {
            if (!ReplaceMatches(window.Chosen, window.Replacement.Text, window.SingleIndex))
                MessageBox.Show(this, SaveStatus.Text, "未替换");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "未替换", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    internal void RevealHit(SearchHit hit, int index)
    {
        if (hit.Kind is "timeline" or "foreshadow") { OpenStoryEntry(hit.Id); return; }
        NavigateToEntry(hit.Id);
        if (_selected?.Id != hit.Id) return;
        var box = hit.Field switch
        {
            TextPart.Group => GroupBox, TextPart.Tags => TagsBox, TextPart.Title => TitleBox,
            TextPart.Summary => SummaryBox, _ => ContentBox
        };
        if (box == GroupBox || box == TagsBox || box == SummaryBox) MetadataExpander.IsExpanded = true;
        var at = hit.Position(index);
        if (box.Text != hit.Text)
        {
            // WPF can normalize line endings while materializing imported plain text.
            at = 0;
            for (int n = 0; n <= index; n++)
            {
                at = box.Text.IndexOf(hit.Query, n == 0 ? 0 : at + hit.Query.Length, hit.Comparison);
                if (at < 0) return;
            }
        }
        box.UpdateLayout(); box.Focus(); box.Select(at, hit.Query.Length); box.BringIntoView();
        var line = box.GetLineIndexFromCharacterIndex(at);
        if (line >= 0) box.ScrollToLine(line);
    }

    internal bool ReplaceMatches(IReadOnlyList<SearchHit> hits, string replacement, int? index = null)
    {
        if (_store == null || !Flush()) return false;
        var candidate = BookSearch.Replace(_project, hits, replacement, index);
        var undo = new BookSearch.UndoStep(candidate, hits);
        if (undo.FieldCount == 0) { SetSaveStatus("替换后的内容相同，没有改动。", false); return false; }
        var count = index == null ? hits.Sum(x => x.Count) : 1;
        if (!CommitToolProject(candidate, $"● 已处理 {count:N0} 处匹配 · 可在创作工具中撤销")) return false;
        _replacementUndo = undo;
        return true;
    }

    private void UndoReplaceClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        if (_replacementUndo == null)
        {
            MessageBox.Show(this,"本次打开书稿后没有可撤销的替换。如需恢复早期稿件，请在项目菜单选择“恢复历史版本…”。","撤销替换");
            return;
        }
        if (MessageBox.Show(this,"撤销本次打开书稿后最近一次替换？其他字段的修改将保留。","撤销替换",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { if (!UndoLastReplace()) MessageBox.Show(this, SaveStatus.Text,"未撤销替换"); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message,"未撤销替换", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    internal bool UndoLastReplace()
    {
        if (_replacementUndo is not { } step || !Flush()) return false;
        var candidate = step.Apply(_project);
        if (!CommitToolProject(candidate,"● 已撤销替换并保存")) return false;
        _replacementUndo = null;
        return true;
    }
}
