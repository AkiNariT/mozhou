using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private sealed record PendingSave(long Revision, NovelProject Snapshot, Dictionary<DateOnly,long> Progress, Task Write);
    private PendingSave? _pendingSave;
    private long _revision;

    private void BeginAutoSave()
    {
        _saveTimer.Stop();
        if (_store == null || !_dirty) return;
        if (_pendingSave != null)
        {
            // Input outpaced the previous write. Leave at most one timer for the latest draft.
            _saveTimer.Start();
            return;
        }
        var store = _store;
        var draft = _project;
        var copy = draft.CreateSaveSnapshot();
        SetSaveStatus("● 正在保存…", false);
        var save = new PendingSave(_revision, copy, new(_pendingWords), Task.Run(() => store.SaveSnapshot(copy, draft)));
        _pendingSave = save;
        save.Write.ConfigureAwait(false).GetAwaiter().OnCompleted(() =>
            Dispatcher.InvokeAsync(() =>
            {
                // A manual flush, close or project change may already have drained this write.
                if (ReferenceEquals(save, _pendingSave) && FinishAutoSave() && _chatSaveFailed) PersistChat();
            }));
    }

    // All document transitions join the worker, never a dispatcher continuation.
    private bool FinishAutoSave()
    {
        if (_pendingSave is not { } save) return true;
        _pendingSave = null;
        try
        {
            save.Write.GetAwaiter().GetResult();
            SaveWritingProgress(save.Progress);
            _project.FormatVersion = Math.Max(_project.FormatVersion, save.Snapshot.FormatVersion);
            if (_revision == save.Revision)
            {
                _project.UpdatedAt = save.Snapshot.UpdatedAt;
                _dirty = false;
                ProtectedSave($"● 已保存到本地 · {DateTime.Now:HH:mm:ss}");
                RefreshAfterSave();
            }
            return true;
        }
        catch (Exception ex) { return SaveFailed(ex); }
    }

    private bool SaveFailed(Exception error)
    {
        if (_dirty && _store?.Protection is { } guard) _ = guard.CheckpointAsync(_project);
        SetSaveStatus(error is ConflictException
            ? "保存暂停：文件已被修改。请先另存副本，若原文件已被替换，请导出正文。"
            : "保存失败：" + error.Message, true);
        SaveStatus.ToolTip = error.Message;
        return false;
    }
}
