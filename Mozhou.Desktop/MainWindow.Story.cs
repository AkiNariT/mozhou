using System.Windows;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private void TimelineClick(object sender, RoutedEventArgs e) => OpenStoryPlanner(false);
    private void ForeshadowClick(object sender, RoutedEventArgs e) => OpenStoryPlanner(true);

    private void OpenStoryEntry(string id)
    {
        var entry = _project.Entries.Find(x => x.Id == id);
        if (entry?.Kind is "timeline" or "foreshadow") OpenStoryPlanner(entry.Kind == "foreshadow", id);
    }

    private void OpenStoryPlanner(bool clue, string? selectedId = null)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        var window = new StoryPlannerWindow(_project, clue, _selected?.Id, selectedId,
            draft => CommitToolProject(draft, clue ? "● 已保存伏笔" : "● 已保存时间线"))
        { Owner = this, Icon = Icon };
        window.ShowDialog();
        if (window.JumpId != null) NavigateToEntry(window.JumpId);
    }

    private void UpdateForeshadowReminder()
    {
        if (ForeshadowReminder == null) return;
        ForeshadowReminder.Visibility = Visibility.Collapsed;
        if (!_project.Entries.Any(e => e.Kind == "foreshadow")) return;
        var rows = new StoryPlanner(_project, _selected?.Id).Rows(true);
        int pending = rows.Count(r => !r.Fields.Resolved);
        int broken = rows.Count(r => r.State == StoryState.Broken);
        var alerts = rows.Where(r => r.State is StoryState.Due or StoryState.Overdue).ToArray();
        int due = alerts.Count(r => r.State == StoryState.Due);
        int overdue = alerts.Length - due;
        ForeshadowReminder.Text = alerts.Length != 0 ? $"本章 {due} · 逾期 {overdue}"
            : broken > 0 ? $"需检查 {broken} 条" : pending > 0 ? $"待回收 {pending} 条" : "已全部回收";
        ForeshadowReminder.ToolTip = string.Join("\n", new[] { $"未回收 {pending} 条，需检查章节 {broken} 条" }
            .Concat(alerts.Take(5).Select(r => r.Label + " · " + r.Fields.Title)));
        ForeshadowReminder.Visibility = Visibility.Visible;
    }
}
