using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mozhou.Core;

public sealed class WritingTotals
{
    public int DailyGoal { get; set; }
    public int BookGoal { get; set; }
    public Dictionary<DateOnly,long> Days { get; set; } = [];
    public long Net(DateOnly day) => Days.GetValueOrDefault(day);
}

// These are writing-session statistics, not manuscript content. A manuscript recovery
// must never move today's counter backwards or turn restored text into new writing.
public sealed class WritingLedger
{
    public string FilePath { get; }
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

    public WritingTotals Update(Dictionary<DateOnly,long> deltas, int? dailyGoal = null, int? bookGoal = null)
    {
        if (dailyGoal is < 0 or > 1000000000 || bookGoal is < 0 or > 1000000000)
            throw new ArgumentOutOfRangeException(nameof(dailyGoal), "目标字数必须介于 0 与 10 亿之间。");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var gate = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var totals = Read();
        if (dailyGoal.HasValue) totals.DailyGoal = dailyGoal.Value;
        if (bookGoal.HasValue) totals.BookGoal = bookGoal.Value;
        foreach (var (day, delta) in deltas)
            totals.Days[day] = checked(totals.Net(day) + delta);
        var temp = FilePath + ".new";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(totals));
            File.Move(temp, FilePath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return totals;
    }
}
