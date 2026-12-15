using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mozhou.Codex;
using Mozhou.Core;

namespace Mozhou.Mac;

// The on-disk schema is shared with the Windows assistant (including pre-service records).
internal sealed class ChatRecord
{
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
    public string? EntryId { get; set; }
    public string? ServiceId { get; set; }
    public string? ServiceName { get; set; }
    public bool Complete { get; set; } = true;
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

internal sealed class AiHistory
{
    private readonly List<ChatRecord> _rows = [];
    public const int DisplayLimit = 40;
    public IReadOnlyList<ChatRecord> Rows => _rows;

    public void Load(byte[]? bytes)
    {
        _rows.Clear();
        if (bytes == null) return;
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[Encoding.UTF8.Preamble.Length..];
        var rows = JsonSerializer.Deserialize<List<ChatRecord>>(json);
        if (rows == null || rows.Any(r => r?.Text == null || r.Role is not ("user" or "assistant")))
            throw new InvalidDataException("对话记录结构无效。");
        _rows.AddRange(rows.TakeLast(100));
    }

    public byte[] Serialize() => JsonSerializer.SerializeToUtf8Bytes(_rows);

    public void Add(ChatRecord row)
    {
        _rows.Add(row);
        if (_rows.Count > 100) _rows.RemoveRange(0, _rows.Count - 100);
    }

    // Legacy rows have no service id and are used by Codex only. An interrupted
    // author request, including one from a legacy chat, must not be replayed.
    public string Prompt(NovelProject book, NovelEntry? source, string instruction,
        bool settings, bool recall, string? service)
    {
        var recent = _rows.Where((row, i) => row.Complete && row.ServiceId == service &&
            (row.Role == "assistant" || i + 1 < _rows.Count &&
            _rows[i + 1] is { Role: "assistant", Complete: true } reply && reply.ServiceId == service))
            .Select(row => (row.Role == "user", row.Text));
        return ProjectContent.BuildPrompt(book, source, instruction, settings, recent, recall);
    }
}

internal sealed record ApiProfile(string Id, string Name, string Address, string[] Models, bool Stream)
{
    public override string ToString() => Name;
}

// Only public configuration goes to disk. An API session (including its credential)
// belongs to a single explicit activation and is never serialized.
internal sealed record AiPreferences(string? CodexPath, string? Model, List<ApiProfile> ApiProfiles)
{
    public static AiPreferences Read(string root)
    {
        var path = Path.Combine(root, "model-settings.json");
        if (!File.Exists(path)) return new(null, null, []);
        var settings = JsonSerializer.Deserialize<AiPreferences>(File.ReadAllBytes(path));
        if (settings?.ApiProfiles == null || settings.ApiProfiles.Any(p =>
            p?.Id == null || p.Name == null || p.Address == null || p.Models == null))
            throw new InvalidDataException("模型配置文件不完整。");
        return settings;
    }

    public void Write(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "model-settings.json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal sealed class ApiSession(ApiProfile profile, ChatApiClient client)
{
    internal ApiProfile Profile { get; } = profile;
    internal ChatApiClient Client { get; } = client;
    internal string ServiceId { get; } = Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(profile.Id + "\n" + client.Endpoint.AbsoluteUri)));

    internal static ApiSession Create(IEnumerable<ApiProfile> profiles, ApiProfile? original,
        string name, string address, string modelList, bool stream, string key)
    {
        name = name.Trim();
        address = address.Trim();
        var models = modelList.Split([',','，','\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (name.Length == 0 || name.Any(char.IsControl) || profiles.Any(p =>
            p.Id != original?.Id && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("请输入未重复的配置名称。");
        if (models.Length == 0 || models.Any(id => id.Length > 160 || id.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))))
            throw new ArgumentException("请填写有效模型 ID，每个最多 160 个字符，不含空格。");
        if (key.Length > 0 && (address.Contains(key) || name.Contains(key) || models.Any(id => id.Contains(key))))
            throw new ArgumentException("请勿将密钥填写在地址、名称或模型中。");
        var profile = new ApiProfile(original?.Id ?? Guid.NewGuid().ToString("N"), name, address, models, stream);
        return new(profile, new ChatApiClient(address, key, stream));
    }
}
