using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;
public partial class MainWindow
{
    private WritingLedger? _ledger;
    private WritingTotals _totals = new();
    private readonly Dictionary<DateOnly,long> _pendingWords = [];
    private string? _statsWarning;
    private static DateOnly LocalDay => DateOnly.FromDateTime(DateTime.Now);

    private void OpenWritingLedger(string path, string id)
    {
        _pendingWords.Clear();
        _ledger = new WritingLedger(SettingsStore.DataRoot, path, id);
        _totals = new(); _statsWarning = null;
        try { _totals = _ledger.Resume(); }
        catch (Exception ex) { _statsWarning = ex.Message; }
    }

    private void TrackWriting(int change)
    {
        if (change == 0 || _ledger == null) return;
        var day = LocalDay;
        _pendingWords[day] = _pendingWords.GetValueOrDefault(day) + change;
        if (_pendingWords[day] == 0) _pendingWords.Remove(day);
    }

    // Record only the delta that belongs to this successful save. Further typing may
    // already have changed the pending total while the background writer was running.
    private void SaveWritingProgress(Dictionary<DateOnly,long> saved)
    {
        if (_ledger == null || (saved.Count == 0 && _statsWarning == null)) return;
        try
        {
            _totals = saved.Count == 0 ? _ledger.Resume() : _ledger.Update(saved);
            _statsWarning = null;
        }
        catch (Exception ex)
        {
            _statsWarning = ex.Message;
            try { _ledger.Defer(saved); }
            catch (Exception queueError)
            {
                _statsWarning += "\n无法暂存统计，请检查本机资料目录：" + queueError.Message;
                UpdateGoalDisplay();
                return;
            }
            // The batch is now durable. Display it locally until the shared ledger can be refreshed.
            foreach (var (day, delta) in saved) _totals.Days[day] = _totals.Net(day) + delta;
        }
        foreach (var (day, delta) in saved)
        {
            var left = _pendingWords.GetValueOrDefault(day) - delta;
            if (left == 0) _pendingWords.Remove(day); else _pendingWords[day] = left;
        }
        UpdateGoalDisplay();
    }

    private void UpdateGoalDisplay()
    {
        var day = LocalDay;
        var net = _totals.Net(day) + _pendingWords.GetValueOrDefault(day);
        int goal = _totals.DailyGoal;
        DailyWords.Text = $"今日净增 {net:N0} 字";
        DailyWords.ToolTip = DailyWords.Text;
        GoalProgress.Value = goal == 0 ? 0 : Math.Clamp(net * 100.0 / goal, 0, 100);
        GoalProgress.Visibility = goal > 0 ? Visibility.Visible : Visibility.Collapsed;
        GoalCaption.Text = _statsWarning != null ? "统计未同步 · 查看" : goal == 0 ? "设置写作目标 →" :
            net >= goal ? "今日目标已达成" : $"还需 {goal - net:N0} 字";
        GoalCaption.ToolTip = _statsWarning ?? $"今日目标 {goal:N0} 字 · 全书目标 {_totals.BookGoal:N0} 字";
    }

    private void GoalsClick(object sender, RoutedEventArgs e)
    {
        if (_ledger == null || _store == null || !Flush()) return;
        try
        {
            if (_pendingWords.Count > 0) SaveWritingProgress(new(_pendingWords));
            if (_pendingWords.Count > 0) throw new InvalidOperationException(_statsWarning);
            _totals = _ledger.Resume(); _statsWarning = null; UpdateGoalDisplay();
            var window = new WritingGoalsWindow(_totals, _statistics.GetChapterWordCount(_project), LocalDay) { Owner = this };
            if (window.ShowDialog() == true)
            {
                _totals = _ledger.Update([], window.Daily, window.Book);
                UpdateGoalDisplay();
            }
        }
        catch (Exception ex)
        {
            _statsWarning = ex.Message; UpdateGoalDisplay();
            MessageBox.Show(this, "书稿不受影响。统计未能更新，请检查本机资料目录。\n" + ex.Message,"写作统计");
        }
    }

    private void OpenMemoryClick(object sender, RoutedEventArgs e)
    {
        NavClick(new Button { Tag = "memory" }, e);
    }

    private void NavigateToEntry(string id)
    {
        if (_store == null || !Flush()) return;
        var entry = _project.Entries.FirstOrDefault(x => x.Id == id);
        if (entry == null) return;
        if (entry.Kind is "timeline" or "foreshadow") { OpenStoryEntry(id); return; }
        if (!SectionNames.ContainsKey(entry.Kind)) return;
        if (_focus && _section != entry.Kind) FocusClick(this, new RoutedEventArgs());
        _section = entry.Kind; RefreshNavigation(); RefreshList(id); EntryList.ScrollIntoView(entry);
    }

    // Dialogs edit a snapshot. A conflict must not make it the new draft or update undo state.
    private bool CommitToolProject(NovelProject candidate, string status, string? navigateToId = null)
    {
        if (_store == null || candidate.Id != _project.Id || _dirty || _pendingSave != null ||
            candidate.UpdatedAt != _project.UpdatedAt)
        {
            SetSaveStatus("稿件已变化，未应用此次操作。请重新打开工具。", true);
            return false;
        }
        var selectedId = _selected?.Id;
        try { _store.Save(candidate); }
        catch (Exception ex) { return SaveFailed(ex); }
        _project = candidate; _revision++;
        CloseReferencePreview();
        ProjectTitle.Text = candidate.Title; Title = candidate.Title + " · 墨舟";
        ProjectDescription.Text = string.IsNullOrWhiteSpace(candidate.Description) ? "属于你的故事，在这里展开。" : candidate.Description;
        if (navigateToId != null && candidate.Entries.Any(x => x.Id == navigateToId && SectionNames.ContainsKey(x.Kind)))
            NavigateToEntry(navigateToId);
        else
        {
            _selected = candidate.Entries.FirstOrDefault(x => x.Id == selectedId);
            RefreshList(); RefreshGraph();
        }
        SetSaveStatus(status, false);
        return true;
    }
}
