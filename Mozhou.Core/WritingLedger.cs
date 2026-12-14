using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mozhou.Core;

public sealed class WritingTotals
{
    public int DailyGoal { get; set; }
    public int BookGoal { get; set; }
    public Dictionary<DateOnly,long> Days { get; set; } = [];
    // Keep receipts only for the files seen at the last commit, until deletion is confirmed.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal HashSet<Guid>? AppliedBatches { get; set; }
    public long Net(DateOnly day) => Days.GetValueOrDefault(day);
}

// These are writing-session statistics, not manuscript content. A manuscript recovery
// must never move today's counter backwards or turn restored text into new writing.
public sealed class WritingLedger
{
    public string FilePath { get; }
    private string PendingDirectory => Path.ChangeExtension(FilePath, ".pending");
    public WritingLedger(string dataRoot, string location, string bookId)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(path + "\0" + bookId));
        FilePath = Path.Combine(dataRoot, "Writing", Convert.ToHexString(key.AsSpan(0, 16)) + ".json");
    }

    public WritingTotals Read()
    {
        try
        {
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var totals = JsonSerializer.Deserialize<WritingTotals>(stream);
            if (totals?.Days == null || totals.DailyGoal < 0 || totals.BookGoal < 0)
                throw new InvalidDataException("写作统计文件内容无效。");
            return totals;
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    // Only successfully saved manuscript edits enter this queue. No book text or path is recorded.
    public void Defer(Dictionary<DateOnly,long> deltas)
    {
        if (deltas.Count == 0) return;
        Directory.CreateDirectory(PendingDirectory);
        var batch = Path.Combine(PendingDirectory, Guid.NewGuid().ToString("N") + ".json");
        var temp = batch + ".new";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, deltas);
                stream.Flush(true);
            }
            File.Move(temp, batch);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public WritingTotals Resume() => Directory.Exists(PendingDirectory)
        && Directory.EnumerateFiles(PendingDirectory, "*.json").Any() ? Update([]) : Read();

    private static void Add(WritingTotals totals, Dictionary<DateOnly,long> deltas)
    {
        foreach (var (day, delta) in deltas)
            totals.Days[day] = checked(totals.Net(day) + delta);
    }

    public WritingTotals Update(Dictionary<DateOnly,long> deltas, int? dailyGoal = null, int? bookGoal = null)
    {
        if (dailyGoal is < 0 or > 1000000000 || bookGoal is < 0 or > 1000000000)
            throw new ArgumentOutOfRangeException(nameof(dailyGoal), "目标字数必须介于 0 与 10 亿之间。");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var gate = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var totals = Read();
        if (dailyGoal.HasValue) totals.DailyGoal = dailyGoal.Value;
        if (bookGoal.HasValue) totals.BookGoal = bookGoal.Value;
        // A process may have exited after replacing the ledger but before removing pending files.
        // Commit the batch IDs and their deltas together under the same per-book lock.
        var batches = new Dictionary<Guid,string>();
        if (Directory.Exists(PendingDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(PendingDirectory, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
                batches.Add(id, path);
                if (totals.AppliedBatches?.Contains(id) == true) continue;
                using var stream = File.OpenRead(path);
                Add(totals, JsonSerializer.Deserialize<Dictionary<DateOnly,long>>(stream)
                    ?? throw new InvalidDataException("待同步写作统计文件内容无效。"));
            }
        }
        totals.AppliedBatches = batches.Count == 0 ? null : [.. batches.Keys];
        Add(totals, deltas);
        var temp = FilePath + ".new";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(totals));
            File.Move(temp, FilePath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        foreach (var path in batches.Values)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return totals;
    }
}
