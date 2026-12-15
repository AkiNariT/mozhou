using Avalonia.Controls;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private BookSearch.UndoStep? _replacementUndo;
    private WritingLedger? _ledger;
    private WritingTotals _totals = new();
    private readonly Dictionary<DateOnly, long> _pendingWords = [];
    private string? _statsWarning;
    private static DateOnly LocalDay => DateOnly.FromDateTime(DateTime.Now);

    private void ResetTools()
    {
        _replacementUndo = null;
        _pendingWords.Clear();
        _ledger = null;
        _totals = new();
        _statsWarning = null;
    }

    private void OpenWritingLedger()
    {
        ResetTools();
        _ledger = new WritingLedger(DataRoot, _store.Location, _project.Id);
        try { _totals = _ledger.Resume(); }
        catch (Exception ex) { _statsWarning = ex.Message; }
    }

    private void TrackWriting(int delta)
    {
        if (delta == 0 || _ledger == null) return;
        var day = LocalDay;
        _pendingWords[day] = _pendingWords.GetValueOrDefault(day) + delta;
        if (_pendingWords[day] == 0) _pendingWords.Remove(day);
    }

    private Dictionary<DateOnly, long> PendingWords() => new(_pendingWords);

    private void SaveWritingProgress(Dictionary<DateOnly, long> saved)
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
                _statsWarning += "\n无法暂存统计，请检查本机资料目录。" + queueError.Message;
                return;
            }
            foreach (var (day, delta) in saved) _totals.Days[day] = _totals.Net(day) + delta;
        }
        // The next edit may belong to a later save or a different calendar day.
        foreach (var (day, delta) in saved)
        {
            var left = _pendingWords.GetValueOrDefault(day) - delta;
            if (left == 0) _pendingWords.Remove(day); else _pendingWords[day] = left;
        }
    }

    private string GoalSummary()
    {
        if (_statsWarning != null) return "统计未同步 · 查看";
        var day = LocalDay;
        long net = _totals.Net(day) + _pendingWords.GetValueOrDefault(day);
        return $"今日净增 {net:N0} 字" + (_totals.DailyGoal == 0 ? "" : net >= _totals.DailyGoal ? " · 已达成" :
            $" · 还需 {_totals.DailyGoal - net:N0} 字");
    }

    private string ForeshadowSummary()
    {
        if (!InBook || !_project.Entries.Any(e => e.Kind == "foreshadow")) return "";
        var rows = new StoryPlanner(_project, _entry?.Id).Rows(true);
        int due = rows.Count(r => r.State == StoryState.Due), overdue = rows.Count(r => r.State == StoryState.Overdue);
        int broken = rows.Count(r => r.State == StoryState.Broken), pending = rows.Count(r => !r.Fields.Resolved);
        return due + overdue > 0 ? $"本章 {due} · 逾期 {overdue}" : broken > 0 ? $"需检查 {broken} 条"
            : pending > 0 ? $"待回收 {pending} 条" : "已全部回收";
    }

    private async Task PreparedTool(Func<Task> show)
    {
        if (!InBook) return;
        var store = _store;
        try
        {
            if (await SafeToLeave() && InBook && store == _store) await show();
        }
        catch (Exception error) { await Ui.Message(this, error.Message); }
    }

    private Task OpenGoals() => PreparedTool(async () =>
    {
        if (_ledger == null) return;
        try
        {
            if (_pendingWords.Count > 0) SaveWritingProgress(PendingWords());
            if (_pendingWords.Count > 0) throw new IOException(_statsWarning);
            _totals = _ledger.Resume();
            _statsWarning = null;
            var view = new GoalsTool(_totals, _statistics.GetChapterWordCount(_project), LocalDay);
            if (await view.ShowDialog<bool>(this))
            {
                _totals = _ledger.Update([], view.DailyGoal, view.BookGoal);
                Status("已保存写作目标");
            }
        }
        catch (Exception ex)
        {
            _statsWarning = ex.Message;
            await Ui.Message(this, "写作统计未同步，请检查本机资料目录。书稿不受影响。\n" + ex.Message);
        }
        finally { UpdateStats(); }
    });

    private async Task ShowToolHit(SearchHit hit, int index)
    {
        if (hit.Kind is "timeline" or "foreshadow") { await ShowPlanner(hit.Kind == "foreshadow", hit.Id); return; }
        if (hit.Field != TextPart.Content) { RevealField(hit, index); return; }
        var entry = _project.Entries.Find(e => e.Id == hit.Id && e.Kind == hit.Kind);
        if (entry == null || entry.Content != hit.Text) throw new ConflictException("章节已变化，请重新查找。");
        Navigate(entry, hit.Position(index), hit.Query.Length);
    }

    private async Task ApplyToolChanges(NovelProject draft, string message)
    {
        if (draft.Id != _project.Id || draft.UpdatedAt != _project.UpdatedAt)
            throw new ConflictException("稿件已变化，请保留填写内容并重新打开工具。");
        if (!await CommitToolProject(draft, message))
            throw new IOException("保存失败，原稿未修改。请保留填写内容并检查主窗口的保存提示。");
    }

    private async Task ApplyToolReplacement(IReadOnlyList<SearchHit> hits, string value, int? index)
    {
        var next = BookSearch.Replace(_project, hits, value, index);
        var undo = new BookSearch.UndoStep(next, hits);
        if (undo.FieldCount == 0) throw new InvalidOperationException("替换前后的内容相同。");
        await ApplyToolChanges(next, $"已处理 {(index.HasValue ? 1 : hits.Sum(h => h.Count)):N0} 处匹配，可在创作工具中撤销");
        _replacementUndo = undo;
    }

    private Task UndoReplacement() => PreparedTool(async () =>
    {
        if (_replacementUndo is not { } undo)
        {
            await Ui.Message(this, "本次打开书稿后没有可撤销的替换。早期稿件可从历史版本恢复。");
            return;
        }
        if (!await Ui.Confirm(this, "撤销本次打开书稿后最近一次替换？其他字段的修改将保留。")) return;
        await ApplyToolChanges(undo.Apply(_project), "已撤销替换并保存");
        _replacementUndo = null;
    });

    private Task OpenSearch(bool replace) => PreparedTool(async () =>
    {
        string selected = _editor.SelectedText ?? "";
        if (selected.Length > 4096 || selected.Contains('\n') || selected.Contains('\r')) selected = "";
        var tool = new SearchTool(_project.CreateSaveSnapshot(), selected, replace, ApplyToolReplacement);
        await tool.ShowDialog<bool>(this);
        if (tool.Destination is { } hit) await ShowToolHit(hit, tool.Occurrence);
    });

    private Task OpenProofread() => PreparedTool(async () =>
    {
        var tool = new ProofTool(_project.CreateSaveSnapshot(), _entry?.Kind == "chapter" ? _entry.Id : null,
            TextToolFiles.Rules(DataRoot), async (hit, value, index) =>
            {
                await ApplyToolReplacement([hit], value, index);
                return _project.CreateSaveSnapshot();
            });
        await tool.ShowDialog<bool>(this);
        if (tool.Destination is { } hit) await ShowToolHit(hit, tool.Occurrence);
    });

    private Task OpenCharacterStats() => PreparedTool(async () =>
    {
        var tool = new CharacterTool(_project.CreateSaveSnapshot(), TextToolFiles.Aliases(DataRoot, _project.Id));
        await tool.ShowDialog<bool>(this);
        if (tool.Destination is { } hit) await ShowToolHit(hit, 0);
        else if (tool.CharacterId != null && _project.Entries.Find(e => e.Id == tool.CharacterId) is { } person)
            Navigate(person);
    });

    private Task OpenComparison() => PreparedTool(async () =>
        await new ComparisonTool(_store, _project, _entry?.Id).ShowDialog<bool>(this));

    private Task OpenPlanner(bool foreshadow) => PreparedTool(() => ShowPlanner(foreshadow, null));

    private async Task ShowPlanner(bool clue, string? selected)
    {
        var tool = new PlannerTool(_project, clue, _entry?.Id, selected,
            draft => ApplyToolChanges(draft, clue ? "已保存伏笔" : "已保存时间线"));
        await tool.ShowDialog<bool>(this);
        if (tool.JumpId != null && _project.Entries.Find(e => e.Id == tool.JumpId) is { } chapter) Navigate(chapter);
    }
}
