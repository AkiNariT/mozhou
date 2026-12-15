using System.Net;
using System.Security.Cryptography;
using System.Text;
using Mozhou.Codex;
using Mozhou.Core;
using Mozhou.Desktop;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static void AiChecks(string tempDir)
    {
        var root = Directory.CreateDirectory(Path.Combine(tempDir, "ai")).FullName;
        var promptSource = ProjectContent.CreateEntry("chapter");
        promptSource.Content = "海风吹过码头，闻雪停在桥上。";
        var person = ProjectContent.CreateEntry("character");
        person.Title = "闻雪";
        person.Content = "只在设定中出现的细节";
        var memory = ProjectContent.CreateEntry("memory");
        memory.Content = "这一句是长期记忆";
        var book = new NovelProject { Entries = [promptSource, person, memory] };
        var history = new AiHistory();
        var old = """
            [{"Role":"user","Text":"旧请求"},{"Role":"assistant","Text":"旧回答"},
             {"Role":"user","Text":"没有回答的请求"},{"Role":"assistant","Text":"已停止","Complete":false},
             {"Role":"user","Text":"其他服务的问题","ServiceId":"other"},{"Role":"assistant","Text":"其他服务的回答","ServiceId":"other"}]
            """;
        history.Load(Encoding.UTF8.GetBytes("\uFEFF" + old));
        var codex = history.Prompt(book, promptSource, "继续写", false, false, null);
        Check(codex.Contains("旧回答") && codex.Contains("旧请求") &&
            !codex.Contains("其他服务") && !codex.Contains("没有回答的请求") && !codex.Contains("已停止"),
            "AI · 旧版 Codex 对话兼容且不复用未完成请求");
        Check(!codex.Contains(person.Content) && !codex.Contains(memory.Content) && codex.Contains(promptSource.Content),
            "AI · 作者可单独关闭关联资料与长期记忆");
        var api = history.Prompt(book, promptSource, "闻雪", true, true, "other");
        Check(api.Contains("其他服务的回答") && !api.Contains("旧回答") && api.Contains(person.Content) && api.Contains(memory.Content),
            "AI · 检索采用当前服务的独立上下文");
        for (var i = 0; i < 130; i++)
            history.Add(new ChatRecord { Text = i.ToString(), Complete = i != 129, ServiceId = "x", EntryId = person.Id });
        Check(history.Rows.Count == 100 && history.Rows[0].Text == "30" && history.Rows[^1].Text == "129" &&
            AiHistory.DisplayLimit == 40, "AI · 仅保留最近一百条对话且显示预算为四十");
        using (var writer = new ProjectStore(Path.Combine(root, "chat.mozhou")))
        {
            writer.Save(book);
            writer.SaveChat(history.Serialize());
            using var reader = new ProjectStore(writer.Location);
            reader.Load();
            var restored = new AiHistory();
            restored.Load(reader.ReadChat());
            Check(restored.Rows[^1] is { Complete: false, ServiceId: "x", Text: "129" } row && row.EntryId == person.Id,
                "AI · 单文档保存保留打断标记与原条目");
        }
        bool rejected = false;
        try { history.Load("""[{"Role":"nobody","Text":"x"}]"""u8.ToArray()); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && history.Rows.Count == 0, "AI · 无效记录不会污染其他书稿");

        var request = FactExtraction.Prepare(promptSource, "闻雪停在桥上");
        var facts = FactExtraction.Parse("""
            [{"kind":"character","title":"闻雪","content":"同名","quote":"闻雪"},
             {"kind":"memory","title":"相遇","content":"无原文依据","quote":"码头"},
             {"kind":"memory","title":"桥上","content":"闻雪停在桥上。","quote":"闻雪停在桥上"}]
            """, request, book);
        Check(facts.Count == 1 && facts[0].Title == "桥上" && !request.Source.Contains("码头"),
            "AI · 选区提取排除同名和选区外引文");
        var copy = book.CreateSaveSnapshot();
        Check(FactExtraction.Append(copy, promptSource, facts).Count == 1 && FactExtraction.Append(copy, promptSource, facts).Count == 0 &&
            book.Entries.Count == 3, "AI · 仅将勾选资料写入目标书稿且不重复添加");

        const string key = "mock-private-test-value";
        const string endpoint = "https://text.example.invalid/v1";
        var session = ApiSession.Create([], null, "测试", endpoint, "A, B，A\nC", true, key);
        var saved = new AiPreferences(null, "local", [session.Profile]);
        saved.Write(root);
        var loaded = AiPreferences.Read(root);
        Check(loaded.ApiProfiles.Single().Models.SequenceEqual(["A", "B", "C"]) &&
            !File.ReadAllText(Path.Combine(root, "model-settings.json")).Contains(key),
            "AI · 服务列表保留模型顺序且不存储密钥");
        var prior = loaded.ApiProfiles.Single();
        var swapped = ApiSession.Create([prior], prior, prior.Name, "https://new.example.invalid", "B", true, "");
        var compatible = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prior.Id + "\n" + endpoint + "/chat/completions")));
        Check(session.ServiceId == compatible && swapped.ServiceId != compatible,
            "AI · Windows 服务标识兼容且切换地址后隔离聊天");
        bool Blocks(string url, string model)
        {
            try { ApiSession.Create([], null, "x", url, model, false, key); return false; }
            catch (ArgumentException) { return true; }
        }
        Check(Blocks("http://example.invalid", "test") && Blocks(endpoint + "/" + key, "test") && Blocks(endpoint, key),
            "AI · 拒绝远程明文服务和误填密钥");

        var transport = new AiTestHandler();
        var client = new ChatApiClient(endpoint, key, true, transport);
        var output = new StringBuilder();
        using var stream = new BufferedTextStream(chunk => output.Append(chunk));
        var response = client.GenerateAsync("测试文稿", "A", stream.Append, CancellationToken.None).GetAwaiter().GetResult();
        Check(transport.Hit && stream.Complete() == "海风" && response == "海风" && output.ToString() == response,
            "AI · 内存模拟流式回答完整保留尾段");
        var candidates = CodexClient.MacExecutables("", null, ":.:../relative").ToList();
        Check(candidates.Contains("/Applications/Codex.app/Contents/Resources/codex") &&
              candidates.Contains("/opt/homebrew/bin/codex") && candidates.Contains("/usr/local/bin/codex") &&
              !candidates.Any(path => path.StartsWith('.')),
            "AI · Mac 自动查找包含桌面应用和常用安装目录，跳过相对路径");
        AiPanelChecks(Path.Combine(root, "headless"));
    }

    private sealed class AiTestHandler : HttpMessageHandler
    {
        internal bool Hit { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Hit = request.RequestUri?.AbsolutePath == "/v1/chat/completions" && request.Method == HttpMethod.Post;
            const string events = """
                data: {"choices":[{"delta":{"content":"海"}}]}
                data: {"choices":[{"delta":{"content":"风"},"finish_reason":"stop"}]}
                data: [DONE]
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(events, Encoding.UTF8, "text/event-stream")
            });
        }
    }
}
