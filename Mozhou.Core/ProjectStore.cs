using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Mozhou.Core;

public sealed class ConflictException(string message) : IOException(message);

public sealed partial class ProjectStore : IDisposable
{
    private const string ProjectName = "project.mozhou.json", PreviousName = "project.mozhou.json.bak", ChatName = "assistant-chat.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private sealed record ManuscriptBaseline(byte[] Bytes, string Id);
    private ManuscriptBaseline? _baseline;
    private NovelProject? _project;
    private byte[]? _chatBaseline;
    private bool _disposed;
    public string Location { get; }
    public bool IsDocument { get; }
    public string Folder { get; }
    public string FilePath => IsDocument ? Location : Path.Combine(Folder, "project.mozhou.json");
    public ProjectImageStore Images { get; }

    public ProjectStore(string location)
    {
        Location = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
        IsDocument = !Directory.Exists(Location) && (File.Exists(Location) || string.Equals(Path.GetExtension(Location), ".mozhou", StringComparison.OrdinalIgnoreCase));
        Folder = IsDocument ? Path.Combine(ProjectImageStore.CacheRoot, Guid.NewGuid().ToString("N")) : Location;
        Images = IsDocument ? new ProjectImageStore(Folder, Location) : new ProjectImageStore(Folder);
    }

    public byte[]? ReadChat()
    {
        ThrowIfDisposed();
        var bytes = IsDocument ? new SingleFileDocument(Location).ReadChat(EnsureSameBook) : ReadLegacyChat();
        _chatBaseline = bytes?.ToArray(); return bytes;
    }

    private byte[]? ReadLegacyChat()
    {
        var path = Path.Combine(Folder, ChatName);
        var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        EnsureSameBook(ReadCurrent());
        return bytes;
    }

    public void SaveChat(byte[] bytes)
    {
        ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(bytes);
        if (IsDocument)
            new SingleFileDocument(Location).WriteChat(bytes, _chatBaseline, EnsureSameBook);
        else
        {
            if (_baseline == null) Directory.CreateDirectory(Folder);
            using var gate = AcquireWriteLock();
            var path = Path.Combine(Folder, ChatName); var temporary = WriteTemporary(path, bytes);
            try
            {
                if (!Same(_chatBaseline, ReadLegacyChat()))
                    throw new ConflictException("小说对话已被其他窗口修改，请重新打开后再保存。");
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        _chatBaseline = bytes.ToArray();
    }

    public void SaveDocumentCopy(string destination, NovelProject current, byte[]? chatOverride = null)
    {
        ThrowIfDisposed(); ArgumentNullException.ThrowIfNull(current);
        if (IsDocument && _baseline != null && !File.Exists(Location))
            throw new FileNotFoundException("源文档已移动或删除，无法生成完整副本。可先导出正文保留当前内容。", Location);
        var target = ValidateDestination(destination);
        if (!string.Equals(Path.GetExtension(target), ".mozhou", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("单文件小说副本须使用 .mozhou 扩展名。");
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("目标已存在，请选择新的小说文件名。");
        var copy = current.CreateSaveSnapshot();
        Validate(copy, upgradeFormat: true);
        copy.UpdatedAt = DateTimeOffset.Now;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(copy, JsonOptions);
        var pending = Images.PendingFiles();
        if (!IsDocument)
        {
            using var gate = Directory.Exists(Folder) ? AcquireWriteLock() : null;
            EnsureCopySource(ReadCurrent(), copy.Id);
            Images.ValidateReferences(copy);
            SingleFileDocument.CreateNew(target, LegacyCopyFiles(bytes, chatOverride));
            return;
        }
        if (_baseline == null && !File.Exists(Location))
        {
            Images.ValidateReferences(copy);
            var files = new Dictionary<string, byte[]> { [ProjectName] = bytes };
            if (chatOverride != null) files[ChatName] = chatOverride;
            SingleFileDocument.CreateProject(target, files, pending); return;
        }

        new SingleFileDocument(Location).CopyTo(target, staged =>
        {
            EnsureCopySource(staged.ReadFile(ProjectName), copy.Id);
            var changes = new Dictionary<string, byte[]?> { [ProjectName] = bytes };
            if (chatOverride != null) changes[ChatName] = chatOverride;
            staged.WriteProject(changes, pending);
            // Check the final staged snapshot, including pending images, before it becomes visible.
            using var verify = new ProjectStore(staged.Path);
            verify.Images.ValidateReferences(verify.Load());
        });
    }

    private IEnumerable<KeyValuePair<string, byte[]>> LegacyCopyFiles(byte[] current, byte[]? chatOverride)
    {
        yield return new(ProjectName, current);
        var previous = Path.Combine(Folder, PreviousName);
        if (File.Exists(previous))
        {
            if (IsLink(previous)) throw new IOException("上一版本不能是符号链接。");
            yield return new(PreviousName, File.ReadAllBytes(previous));
        }
        var backups = Path.Combine(Folder, "backups");
        if (Directory.Exists(backups))
        {
            if (IsLink(backups)) throw new IOException("备份目录不能是符号链接。");
            foreach (var path in Directory.GetFiles(backups, "*.json").OrderBy(path => path, StringComparer.Ordinal))
            {
                if (IsLink(path)) throw new IOException("历史备份不能是符号链接。");
                var name = "backups/" + Path.GetFileName(path);
                yield return new(name, HistoryStorage.Decode(name, File.ReadAllBytes(path)));
            }
        }
        var chat = Path.Combine(Folder, ChatName);
        if (chatOverride != null) yield return new(ChatName, chatOverride);
        else if (File.Exists(chat))
        {
            if (IsLink(chat)) throw new IOException("对话记录不能是符号链接。");
            yield return new(ChatName, File.ReadAllBytes(chat));
        }
        foreach (var image in Images.EnumerateFiles()) yield return new("assets/images/" + Path.GetFileName(image), File.ReadAllBytes(image));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // A completed task or closed dialog can still reference this store for a while.
        _project = null;
        _baseline = null;
        _encodedChapters = null;
        _chatBaseline = null;
        lock (_previews) _previews.Clear();
        if (IsDocument) Images.DisposeDocumentCache();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ProjectStore));
    }

    public NovelProject Load()
    {
        ThrowIfDisposed();
        var bytes = ReadCurrent() ?? throw new FileNotFoundException("小说正文不存在。", FilePath);
        var project = Parse(bytes);
        _baseline = new(bytes, project.Id); _project = project;
        return project;
    }

    public void Save(NovelProject project)
    {
        SaveCore(project);
        Protection?.ClearDraft();
        Protection?.Backup(this, project);
    }

    private void SaveCore(NovelProject project)
    {
        ThrowIfDisposed(); Validate(project, upgradeFormat: true);
        if (IsDocument) { SaveDocument(project); return; }
        Directory.CreateDirectory(Folder);
        using var gate = AcquireWriteLock();
        var previous = ReadCurrent();
        EnsureUnchanged(previous);
        // _baseline 仅在成功加载、保存或恢复后更新；逐字节检查已确认旧稿与已验证的基线一致。
        project.UpdatedAt = DateTimeOffset.Now;
        var bytes = SerializeManuscript(project);
        var temporary = WriteTemporary(FilePath, bytes);
        try
        {
            EnsureUnchanged(ReadCurrent());
            if (previous != null) ReplaceWithHistory(temporary, previous, rotatePrevious: true);
            else File.Move(temporary, FilePath, false);
            _baseline = new(bytes, project.Id); _project = project;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    // The background writer owns snapshot. Keep exports bound to the UI's draft without reading it on this thread.
    public void SaveSnapshot(NovelProject snapshot, NovelProject live)
    {
        ArgumentNullException.ThrowIfNull(live);
        SaveCore(snapshot);
        _project = live;
        // The editor knows whether more input arrived while this write ran.
        // It clears the session draft only when this is still the latest revision.
        Protection?.Backup(this, snapshot);
    }

    public IReadOnlyList<string> ListHistory()
    {
        ThrowIfDisposed();
        if (IsDocument) return new SingleFileDocument(Location).ListFiles("backups/").Reverse().ToArray();
        var directory = Path.Combine(Folder, "backups");
        if (!Directory.Exists(directory)) return [];
        if (IsLink(directory)) throw new IOException("备份目录不能是符号链接。");
        return Directory.EnumerateFiles(directory, "project-*.json")
            .Where(path => !IsLink(path))
            .Select(path => "backups/" + Path.GetFileName(path))
            .OrderByDescending(name => name, StringComparer.Ordinal).ToArray();
    }

    private string CheckedHistoryName(string name)
    {
        ThrowIfDisposed();
        SingleFileDocument.ValidateName(name);
        if (!name.StartsWith("backups/", StringComparison.Ordinal)) throw new InvalidDataException("请选择一份保存历史。");
        if (_baseline == null) throw new InvalidOperationException("请先打开小说，再选择历史版本。");
        return name;
    }

    public NovelProject RestoreHistory(string name) => Restore(CheckedHistoryName(name))!;
    public NovelProject RestorePrevious() => Restore(null)!;

    // Editors flush first. A byte-identical target should leave their live model and undo state intact.
    public NovelProject? RestoreIfChanged(string? historyName)
        => Restore(historyName == null ? null : CheckedHistoryName(historyName), keepLiveIfSame: true);

    private NovelProject? Restore(string? historyName, bool keepLiveIfSame = false)
    {
        ThrowIfDisposed();
        if (IsDocument) return RestoreDocument(historyName, keepLiveIfSame);
        Directory.CreateDirectory(Folder);
        using var gate = AcquireWriteLock();
        var current = ReadCurrent();
        if (_baseline != null) EnsureUnchanged(current); // A fresh store must still be able to recover a missing or damaged manuscript.
        var backup = historyName == null ? File.ReadAllBytes(FilePath + ".bak") : ReadLegacyHistory(historyName);
        if (Same(current, backup)) return UnchangedRestore(backup, keepLiveIfSame);
        var restored = ValidateRestore(backup, historyName, current);
        var temporary = WriteTemporary(FilePath, backup);
        try
        {
            if (!Same(current, ReadCurrent())) throw new ConflictException("恢复期间文件被其他程序修改，请重新打开后重试。");
            if (current != null)
            {
                // Recovery from .bak can involve a broken main. Only a named restore has a
                // verified current manuscript, so only that operation may rotate .bak.
                ReplaceWithHistory(temporary, current, rotatePrevious: historyName != null);
            }
            else File.Move(temporary, FilePath, false);
            _baseline = new(backup, restored.Id); _project = restored;
            return restored;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private byte[] ReadLegacyHistory(string name)
    {
        var directory = Path.Combine(Folder, "backups");
        var path = Path.Combine(directory, Path.GetFileName(name));
        if (IsLink(directory) || IsLink(path)) throw new IOException("历史备份不能是符号链接。");
        // Older applications may have exported a packed document row directly to a ZIP.
        return HistoryStorage.Decode(name, File.ReadAllBytes(path));
    }

    private NovelProject? UnchangedRestore(byte[] backup, bool keepLiveIfSame)
    {
        if (!Same(backup, ReadCurrent())) throw new ConflictException("恢复期间文件被其他程序修改，请重新打开后重试。");
        if (keepLiveIfSame && _baseline != null) return null;
        var restored = Parse(backup);
        _baseline = new(backup, restored.Id); _project = restored;
        return restored;
    }

    private NovelProject ValidateRestore(byte[] backup, string? historyName, byte[]? current)
    {
        var restored = Parse(backup);
        EnsureProjectId(restored.Id);
        if (_baseline == null && current != null)
        {
            // A fresh store may be rescuing an unreadable main, or restoring a valid unopened one.
            string? currentId = null;
            try { currentId = Parse(current).Id; }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
            if (currentId != null && currentId != restored.Id)
                throw new ConflictException("上一版本属于其他作品，未覆盖当前小说。");
        }
        if (historyName != null) Images.ValidateReferences(restored, includePending: false);
        return restored;
    }

    private void SaveDocument(NovelProject project)
    {
        // The writer checks these exact bytes inside BEGIN IMMEDIATE before changing
        // any row. Reuse them for both backups instead of rereading the entire draft.
        if (_baseline != null && !File.Exists(Location)) EnsureUnchanged(null);
        if (_baseline == null && File.Exists(Location))
            throw new ConflictException("现有小说文档尚未成功读取，未覆盖原文件。");
        project.UpdatedAt = DateTimeOffset.Now;
        var bytes = SerializeManuscript(project);
        var pending = Images.PendingFiles();
        if (_baseline == null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Location)!);
            SingleFileDocument.CreateProject(Location, new Dictionary<string, byte[]> { [ProjectName] = bytes }, pending);
        }
        else
        {
            var document = new SingleFileDocument(Location);
            var previous = _baseline.Bytes;
            var changes = new Dictionary<string, byte[]?> { [ProjectName] = bytes, [PreviousName] = previous };
            AddDocumentHistory(document, changes, previous);
            document.WriteProject(changes, pending, previous);
        }
        // Retain pending imports on every failure so a complete rescue copy remains possible.
        _baseline = new(bytes, project.Id); _project = project;
        Images.AcceptPending(pending);
    }

    private NovelProject? RestoreDocument(string? historyName, bool keepLiveIfSame)
    {
        var document = new SingleFileDocument(Location);
        var current = document.ReadFile(ProjectName);
        if (_baseline != null) EnsureUnchanged(current);
        var backup = document.ReadFile(historyName ?? PreviousName)
            ?? throw new FileNotFoundException(historyName == null ? "小说文档没有上一版本。" : "所选历史版本已不存在，请重新选择。", Location);
        if (Same(current, backup)) return UnchangedRestore(backup, keepLiveIfSame);
        var restored = ValidateRestore(backup, historyName, current);
        var changes = new Dictionary<string, byte[]?> { [ProjectName] = backup };
        if (historyName != null) changes[PreviousName] = current;
        if (current != null) AddDocumentHistory(document, changes, current);
        document.WriteFiles(changes, expectedProject: current, checkProject: true);
        _baseline = new(backup, restored.Id); _project = restored;
        return restored;
    }

    private static void AddDocumentHistory(SingleFileDocument document, IDictionary<string, byte[]?> changes, byte[] previous)
    {
        var name = $"backups/project-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.json";
        changes[name] = previous;
        foreach (var old in document.ListFiles("backups/").Reverse().Skip(29))
            changes[old] = null;
    }

    public void CreateBackup(string destinationZip)
    {
        ThrowIfDisposed();
        if (IsDocument)
        {
            var target = ValidateDestination(destinationZip);
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("备份目标已存在，请选择新的文件名。");
            var temporaryZip = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new SingleFileDocument(Location).ExportZip(temporaryZip);
                // Validate the exact exported snapshot, even if another window saved while it was made.
                using (var zip = ZipFile.OpenRead(temporaryZip))
                {
                    var main = zip.GetEntry(ProjectName) ?? throw new FileNotFoundException("小说正文不存在。", Location);
                    using var input = main.Open(); using var memory = new MemoryStream(); input.CopyTo(memory);
                    var savedProject = Parse(memory.ToArray());
                    EnsureProjectId(savedProject.Id);
                    var files = zip.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var image in savedProject.Entries.SelectMany(entry => entry.Images))
                        if (!files.Contains("assets/images/" + image.FileName)) throw new FileNotFoundException("小说文档缺少参考图片：" + image.FileName);
                }
                File.Move(temporaryZip, target, false);
            }
            finally { if (File.Exists(temporaryZip)) File.Delete(temporaryZip); }
            return;
        }
        using var gate = AcquireWriteLock();
        var current = File.ReadAllBytes(FilePath);
        var project = Parse(current);
        EnsureProjectId(project.Id);
        var images = new ProjectImageStore(Folder);
        images.ValidateReferences(project);
        var imageFiles = images.EnumerateFiles();
        var destination = ValidateDestination(destinationZip);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    AddZipBytes(zip, "project.mozhou.json", current);
                    if (File.Exists(FilePath + ".bak")) AddZipFile(zip, FilePath + ".bak", "project.mozhou.json.bak");
                    var backups = Path.Combine(Folder, "backups");
                    if (Directory.Exists(backups) && !IsLink(backups))
                        foreach (var path in Directory.GetFiles(backups, "*.json").Where(p => !IsLink(p)).OrderBy(p => p, StringComparer.Ordinal))
                            AddZipFile(zip, path, "backups/" + Path.GetFileName(path));
                    // 助手聊天记录若存在，同属小说备份；不扫描小说目录外或凭据文件。
                    var chat = Path.Combine(Folder, "assistant-chat.json");
                    if (File.Exists(chat) && !IsLink(chat)) AddZipFile(zip, chat, "assistant-chat.json");
                    foreach (var image in imageFiles) AddZipFile(zip, image, "assets/images/" + Path.GetFileName(image));
                }
                output.Flush(true);
            }
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void ExportMarkdown(string destination) => Export(destination, true);
    public void ExportText(string destination) => Export(destination, false);

    private void Export(string destination, bool markdown, NovelProject? prepared = null, bool overwrite = true)
    {
        ThrowIfDisposed();
        var project = prepared ?? _project ?? Load();
        var text = new StringBuilder().AppendLine(markdown ? "# " + project.Title : project.Title).AppendLine();
        string? lastGroup = null;
        foreach (var entry in project.Entries.Where(e => e.Kind == "chapter"))
        {
            if (entry.Group != lastGroup && !string.IsNullOrWhiteSpace(entry.Group))
                text.AppendLine(markdown ? "## " + entry.Group : entry.Group).AppendLine();
            lastGroup = entry.Group;
            text.AppendLine(markdown ? "### " + entry.Title : entry.Title).AppendLine().AppendLine(entry.Content).AppendLine();
        }
        var path = ValidateDestination(destination);
        var temporary = WriteTemporary(path, Encoding.UTF8.GetBytes(text.ToString()));
        try { File.Move(temporary, path, overwrite); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private string ValidateDestination(string destination)
    {
        var full = Path.GetFullPath(destination);
        if (IsDocument && (string.Equals(full, Location, StringComparison.OrdinalIgnoreCase) ||
            new[] { "-journal", "-wal", "-shm" }.Any(suffix => string.Equals(full, Location + suffix, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(full, Folder, StringComparison.OrdinalIgnoreCase) || full.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("导出目标不能覆盖小说文档、数据库日志或图片缓存。");
        var backupRoot = Path.Combine(Folder, "backups") + Path.DirectorySeparatorChar;
        var assetsRoot = Path.Combine(Folder, "assets");
        if (string.Equals(full, FilePath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(full, FilePath + ".bak", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(full, Path.Combine(Folder, "assistant-chat.json"), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(full, Path.Combine(Folder, "project.mozhou.lock"), StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(full, assetsRoot, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(assetsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("导出目标不能覆盖小说数据或内部备份。");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return full;
    }

    private FileStream AcquireWriteLock()
    {
        try { return new FileStream(Path.Combine(Folder, "project.mozhou.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new ConflictException("另一个墨舟窗口正在保存，请稍后重试。" + ex.Message); }
    }

    private byte[]? ReadCurrent() => !File.Exists(FilePath) ? null : IsDocument ? new SingleFileDocument(Location).ReadFile(ProjectName) : File.ReadAllBytes(FilePath);
    private static bool Same(byte[]? left, byte[]? right) => left == null ? right == null : right != null && left.AsSpan().SequenceEqual(right);
    private void EnsureUnchanged(byte[]? current)
    {
        if (!Same(_baseline?.Bytes, current))
            throw new ConflictException("小说文件已被其他程序修改或删除。为保护两份内容，本次保存已停止，请备份当前文字并重新打开小说。");
    }

    // A newer revision of the same book is valid for chat and for rescuing a conflicting draft.
    private void EnsureSameBook(byte[]? current)
    {
        if (_baseline != null && !Same(_baseline.Bytes, current))
            EnsureProjectId(current == null ? null : Parse(current).Id);
    }

    private void EnsureProjectId(string? id)
    {
        if (_baseline != null && _baseline.Id != id)
            throw new ConflictException("原位置的小说已移动或被其他作品替换。请先导出当前正文，再重新打开原稿。");
    }

    private void EnsureCopySource(byte[]? current, string draftId)
    {
        var sourceId = current == null ? null : Parse(current).Id;
        EnsureProjectId(sourceId);
        if (sourceId != null && sourceId != draftId)
            throw new ConflictException("当前草稿与源文档属于不同作品，未生成副本。请先导出正文。");
    }

    private void ReplaceWithHistory(string newMain, byte[] current, bool rotatePrevious)
    {
        var directory = Path.Combine(Folder, "backups");
        if (Directory.Exists(directory) && IsLink(directory)) throw new IOException("备份目录不能是符号链接。");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"project-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.json");
        var temporary = WriteTemporary(path, current);
        try { File.Move(temporary, path, false); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        try
        {
            if (!Same(current, ReadCurrent())) throw new ConflictException("替换期间文件已被其他程序修改，请重新打开后重试。");
            File.Replace(newMain, FilePath, rotatePrevious ? FilePath + ".bak" : null, true);
        }
        catch
        {
            // Never evict the selected oldest version on a failed replacement. If the
            // original is gone or unreadable, keep our safety copy as well.
            try { if (Same(current, ReadCurrent())) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        // A cleanup error after the commit must not turn a successful save into a failed one.
        // A locked surplus history remains recoverable and is retried on the next save.
        try { TrimBackups(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void TrimBackups()
    {
        var directory = Path.Combine(Folder, "backups");
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "project-*.json").OrderByDescending(p => p, StringComparer.Ordinal).Skip(30))
            File.Delete(file);
    }

    private static string WriteTemporary(string target, byte[] bytes)
    {
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
            stream.Write(bytes); stream.Flush(true);
            return temporary;
        }
        catch { if (File.Exists(temporary)) File.Delete(temporary); throw; }
    }

    private static NovelProject Parse(byte[] bytes)
    {
        ReadOnlyMemory<byte> content = bytes;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) content = content[3..];
        using var document = JsonDocument.Parse(content);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            new[] { "FormatVersion", "Id", "Title", "Entries", "Relations" }.Any(name => !document.RootElement.TryGetProperty(name, out _)))
            throw new InvalidDataException("小说文件缺少必要结构，未作任何修改。");
        var project = document.RootElement.Deserialize<NovelProject>(JsonOptions) ?? throw new InvalidDataException("小说文件内容为空。");
        Validate(project); return project;
    }

    private static void Validate(NovelProject project, bool upgradeFormat = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.FormatVersion is < 1 or > 3) throw new InvalidDataException("此小说文件版本不受支持，请勿覆盖原文件。");
        if (string.IsNullOrWhiteSpace(project.Id) || project.Title == null || project.Description == null || project.Entries == null || project.Relations == null)
            throw new InvalidDataException("小说文件缺少必要字段。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var imageIds = new HashSet<string>(StringComparer.Ordinal);
        var requiredFormat = 1;
        foreach (var entry in project.Entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id) || !ids.Add(entry.Id) || entry.Kind == null || entry.Title == null || entry.Group == null || entry.Summary == null || entry.Content == null || entry.Tags == null || entry.Color == null || entry.LinkedIds == null || entry.Images == null || !double.IsFinite(entry.X) || !double.IsFinite(entry.Y))
                throw new InvalidDataException("小说条目缺少字段、编号重复或坐标无效。");
            foreach (var image in entry.Images)
            {
                ProjectImageStore.ValidateDescriptor(image);
                var classified = image.Hairstyle.Length > 0 || image.Outfit.Length > 0 || image.LookName.Length > 0;
                requiredFormat = Math.Max(requiredFormat, classified ? 3 : 2);
                if (!imageIds.Add(image.Id)) throw new InvalidDataException("参考图片编号重复。");
            }
        }
        var relationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in project.Relations)
            if (edge == null || string.IsNullOrWhiteSpace(edge.Id) || !relationIds.Add(edge.Id) || !ids.Contains(edge.FromId) || !ids.Contains(edge.ToId) || edge.Label == null || edge.Note == null || edge.Color == null)
                throw new InvalidDataException("人物关系含无效条目或编号。");
        if (project.FormatVersion < requiredFormat)
        {
            if (!upgradeFormat) throw new InvalidDataException($"此稿件的参考图片数据需要格式版本 {requiredFormat}，原文件未修改。");
            project.FormatVersion = requiredFormat;
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static void AddZipFile(ZipArchive archive, string path, string name)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        using var output = archive.CreateEntry(name, CompressionLevel.Optimal).Open();
        if (name.StartsWith("backups/", StringComparison.Ordinal)) HistoryStorage.ExportLegacy(name, input, output);
        else input.CopyTo(output, 64 * 1024);
    }
    private static void AddZipBytes(ZipArchive archive, string name, byte[] bytes)
    {
        using var stream = archive.CreateEntry(name, CompressionLevel.Optimal).Open(); stream.Write(bytes);
    }
}
