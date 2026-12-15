using System.Security.Cryptography;
using System.Text;

namespace Mozhou.Core;

// Recovery never writes into the active project. Snapshot names are local and are
// independent for duplicate books, relocated projects and concurrent windows.
public sealed class RecoveryPoint
{
    internal RecoveryPoint(string file)
    {
        FileName = file;
        var name = Path.GetFileNameWithoutExtension(file);
        IsDraft = name.StartsWith("draft-", StringComparison.Ordinal);
        Title = name[(name.IndexOf('-', 6) + 1)..];
        Saved = File.GetLastWriteTimeUtc(file);
    }

    internal string FileName { get; }
    public bool IsDraft { get; }
    public string Title { get; }
    public DateTime Saved { get; }
    public override string ToString() => $"{Saved.ToLocalTime():yyyy-MM-dd HH:mm:ss}    {(IsDraft ? "文字草稿" : "独立备份")}    {Title}";

    public void Recover(string destination)
    {
        ManuscriptProtection.CheckPath(FileName);
        if (!string.Equals(Path.GetExtension(destination), ".mozhou", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择新的 .mozhou 文件名。");
        // WinSQLite has a much smaller path budget than System.IO, including for
        // the rollback journal. Keep SQL operations out of the hashed subfolder.
        var input = FileName;
        var root = Path.GetDirectoryName(Path.GetDirectoryName(input))!;
        if (OperatingSystem.IsWindows() && Encoding.UTF8.GetByteCount(input) > 220)
        {
            input = Path.Combine(root, Path.GetRandomFileName());
            File.Copy(FileName, input, overwrite: false);
        }
        try { new SingleFileDocument(input).CopyTo(destination, candidate =>
        {
            using var verify = new ProjectStore(candidate.Path);
            var project = verify.Load();
            var folder = Path.GetFileName(Path.GetDirectoryName(FileName))!;
            if (!folder.StartsWith(ManuscriptProtection.Key(project.Id)+"-", StringComparison.Ordinal))
                throw new InvalidDataException("作品编号与恢复记录不符，已停止。");
            verify.Images.ValidateReferences(project);
        }); }
        finally { if (input != FileName) File.Delete(input); }
    }
}

public sealed class ManuscriptProtection
{
    public const int IntervalSeconds = 15;
    public const string Description =
        "连续编辑每 15 秒保留一份文字草稿，不含图片和聊天。正文保存成功后清除本次草稿。\n" +
        "保存时每 6 小时最多创建一次独立备份，含当时的图片和聊天，不含历史。每本最多 7 份、约 512 MiB，至少保留最新一份。仅在本机保存，恢复会另存新文件。";
    private readonly string _parent, _folder, _id, _draft;
    private readonly object _gate = new();
    private long _generation;
    private int _writing;
    private DateTime _nextBackup;
    private volatile string? _draftIssue, _backupIssue;
    public string? Warning => _draftIssue ?? _backupIssue;

    internal ManuscriptProtection(string root, string location, NovelProject book)
    {
        _id = book.Id;
        _parent = Path.Combine(Path.GetFullPath(root), "Recovery");
        if (OperatingSystem.IsWindows()) location = location.ToUpperInvariant();
        _folder = Path.Combine(_parent, Key(book.Id)+"-"+Key(location));
        _draft = Path.Combine(_folder, Name("draft", book.Title));
    }

    internal static string Key(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0,16));

    private static string Name(string prefix, string title)
    {
        string safe = string.Concat(title.EnumerateRunes().Where(c => Rune.IsLetterOrDigit(c)).Take(20));
        return $"{prefix}-{Guid.NewGuid():N}-{(safe.Length == 0 ? "未命名" : safe)}.mzr";
    }

    private static void NoLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("恢复记录和目录不能是链接。");
    }

    internal static void CheckPath(string file)
    {
        var folder = Path.GetDirectoryName(file)!;
        NoLink(Path.GetDirectoryName(folder)!);
        NoLink(folder);
        NoLink(file);
    }

    private void EnsureFolder()
    {
        foreach (string dir in new[] { _parent, _folder })
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
            else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            NoLink(dir);
        }
    }

    private static IEnumerable<RecoveryPoint> Read(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        NoLink(folder);
        foreach (var file in Directory.EnumerateFiles(folder, "*.mzr"))
        {
            var name = Path.GetFileName(file);
            if (!(name.StartsWith("draft-", StringComparison.Ordinal) || name.StartsWith("saved-", StringComparison.Ordinal))
                || name.Length < 44 || name[38] != '-' || !Guid.TryParseExact(name.AsSpan(6,32), "N", out _)) continue;
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) yield return new RecoveryPoint(file);
        }
    }

    public static RecoveryPoint[] All(string root)
    {
        string parent = Path.Combine(Path.GetFullPath(root), "Recovery");
        if (!Directory.Exists(parent)) return [];
        NoLink(parent);
        return Directory.EnumerateDirectories(parent).Where(path => Path.GetFileName(path).Length == 65)
            .SelectMany(Read).OrderByDescending(item => item.Saved).ToArray();
    }

    public RecoveryPoint[] Items()
    {
        if (!Directory.Exists(_parent)) return [];
        NoLink(_parent);
        return Read(_folder).OrderByDescending(item => item.Saved).ToArray();
    }

    public bool HasDraft
    {
        get
        {
            try { return Items().Any(x => x.IsDraft); }
            catch (Exception e) { _draftIssue = "无法读取本机草稿。" + e.Message; return false; }
        }
    }

    // UI captures a snapshot before yielding. Publish under a generation check so
    // a slow earlier draft cannot reappear after a successful manual save.
    public Task CheckpointAsync(NovelProject current)
    {
        if (current.Id != _id || Interlocked.Exchange(ref _writing,1) != 0) return Task.CompletedTask;
        long version = Interlocked.Increment(ref _generation);
        var snapshot = current.CreateSaveSnapshot();
        foreach (var entry in snapshot.Entries) entry.Images.Clear();
        return Task.Run(() =>
        {
            try
            {
                EnsureFolder();
                var stage = Path.Combine(_parent, Path.GetRandomFileName() + ".mozhou");
                try
                {
                    using (var writer = new ProjectStore(stage)) writer.Save(snapshot);
                    lock (_gate)
                    {
                        if (_generation != version) return;
                        File.Move(stage, _draft, true);
                        _draftIssue = null;
                    }
                }
                finally { if (File.Exists(stage)) File.Delete(stage); }
                // Never evict another active writer's draft during routine saves.
                foreach (var stale in Items().Where(x => x.IsDraft).Skip(8))
                    if (stale.Saved < DateTime.UtcNow.AddDays(-7)) File.Delete(stale.FileName);
            }
            catch (Exception e) { _draftIssue = "本机文字草稿保存失败。" + e.Message; }
            finally { Volatile.Write(ref _writing,0); }
        });
    }

    public void ClearDraft()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _generation);
            try
            {
                if (File.Exists(_draft)) { CheckPath(_draft); File.Delete(_draft); }
                _draftIssue = null;
            }
            catch (Exception e) { _draftIssue = "本机旧草稿未能清理。" + e.Message; }
        }
    }

    internal void Backup(ProjectStore store, NovelProject book)
    {
        var now = DateTime.UtcNow;
        if (now < _nextBackup || book.Id != _id) return;
        try
        {
            EnsureFolder();
            var latest = Items().FirstOrDefault(x => !x.IsDraft);
            if (latest != null && latest.Saved <= now && latest.Saved > now.AddHours(-6))
            {
                _nextBackup = latest.Saved.AddHours(6);
                _backupIssue = null;
                return;
            }
            string stage = Path.Combine(_parent, Path.GetRandomFileName() + ".mozhou");
            string destination = Path.Combine(_folder, Name("saved",book.Title));
            try
            {
                store.CopyCurrent(stage, book);
                File.Move(stage, destination);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
            _nextBackup = now.AddHours(6);
            // Keep at least the new backup, even if that book alone exceeds the budget.
            long size = new FileInfo(destination).Length;
            int kept = 1;
            foreach (var older in Items().Where(x => !x.IsDraft && x.FileName != destination))
            {
                size += new FileInfo(older.FileName).Length;
                if (++kept > 7 || size > 512L * 1024 * 1024) File.Delete(older.FileName);
            }
            _backupIssue = null;
        }
        catch (Exception e)
        {
            _nextBackup = now.AddMinutes(1);
            _backupIssue = "本机独立备份失败。" + e.Message;
        }
    }
}

public sealed partial class ProjectStore
{
    public ManuscriptProtection? Protection { get; private set; }

    public ManuscriptProtection EnableProtection(string root, NovelProject book)
    {
        ThrowIfDisposed();
        if (_baseline == null || book.Id != _baseline.Id) throw new ConflictException("请先重新打开当前作品。");
        return Protection = new ManuscriptProtection(root, Location, book);
    }

    // Backups carry the persisted project, its chat and its referenced images.
    // Exclude historical rows and abandoned images so costs do not multiply by 30.
    internal void CopyCurrent(string stage, NovelProject saved)
    {
        var bytes = _baseline!.Bytes;
        var pictures = saved.Entries.SelectMany(x => x.Images).Select(x => x.FileName).ToHashSet(StringComparer.Ordinal);
        if (IsDocument)
        {
            new SingleFileDocument(Location).CopyCurrent(stage, pictures, bytes);
        }
        else
        {
            using var gate = AcquireWriteLock();
            EnsureUnchanged(ReadCurrent());
            SingleFileDocument.CreateNew(stage, CurrentFiles());
        }
        using var check = new ProjectStore(stage);
        check.Images.ValidateReferences(check.Load());

        IEnumerable<KeyValuePair<string,byte[]>> CurrentFiles()
        {
            yield return new(ProjectName,bytes);
            var chat = Path.Combine(Folder, ChatName);
            if (File.Exists(chat) && !IsLink(chat)) yield return new(ChatName, File.ReadAllBytes(chat));
            foreach (var image in Images.EnumerateFiles())
                if (pictures.Contains(Path.GetFileName(image)))
                    yield return new("assets/images/"+Path.GetFileName(image),File.ReadAllBytes(image));
        }
    }
}
