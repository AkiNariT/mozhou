using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using Mozhou.Codex;
using Mozhou.Desktop;

internal static class ApiDesktopChecks
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        internal int Calls;
        internal string? Body, Url, Auth;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string Reply = "";
        internal bool Streaming;
        internal bool Wait;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Url = request.RequestUri!.AbsoluteUri;
            Auth = request.Headers.Authorization?.ToString();
            Body = await request.Content!.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (Wait) await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Reply, Encoding.UTF8, Streaming ? "text/event-stream" : "application/json")
            };
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        const string address = "https://example.invalid/custom/v1/";
        const string secret = "fake-secret-abc";
        bool Fails(Action action)
        {
            try { action(); return false; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return !ex.ToString().Contains(secret);
            }
        }
        foreach (string unsafeUrl in new[] { "http://example.invalid", "http://localhost.bad.invalid/", "ftp://localhost",
            "https://user:key@example.invalid", address + "?key=" + secret, address + "#key", "not a URL" })
            check(Fails(() => ChatApiClient.ResolveEndpoint(unsafeUrl)), "reject unsafe API URL " + unsafeUrl.Split(':')[0]);
        check(ChatApiClient.ResolveEndpoint("http://localhost:11434").AbsolutePath == "/v1/chat/completions"
            && ChatApiClient.ResolveEndpoint("http://[::1]/v1/chat/completions").AbsolutePath == "/v1/chat/completions"
            && ChatApiClient.ResolveEndpoint("http://127.0.0.1:9999/gateway/").AbsolutePath == "/gateway/chat/completions",
            "local endpoints, custom prefixes and full URLs");
        check(Fails(() => new ChatApiClient(address, secret + "\r\ninvalid", true)), "reject malformed key before sending");
        var fake = new FakeHandler { Reply = """{"choices":[{"message":{"content":"墨舟"},"finish_reason":"stop"}]}""" };
        var client = new ChatApiClient(address, secret, false, fake);
        var deltas = new StringBuilder();
        string Generate(CancellationToken ct = default) =>
            client.GenerateAsync("只发本段。", "a/model", t => deltas.Append(t), ct).GetAwaiter().GetResult();
        check(fake.Calls == 0 && Generate() == "墨舟" && fake.Calls == 1, "manual request and non-stream response");
        using var body = JsonDocument.Parse(fake.Body!);
        var obj = body.RootElement;
        check(fake.Url == address + "chat/completions" && fake.Auth == "Bearer " + secret && !fake.Body!.Contains(secret)
            && obj.GetProperty("model").GetString() == "a/model" && !obj.GetProperty("stream").GetBoolean()
            && obj.GetProperty("messages").GetArrayLength() == 1 && obj.GetProperty("messages")[0].GetProperty("content").GetString() == "只发本段。",
            "only reviewed prompt, chosen model and per-request authentication");
        fake.Status = HttpStatusCode.TemporaryRedirect; fake.Reply = secret;
        check(Fails(() => Generate()) && fake.Calls == 2, "refuse redirects");
        fake.Status = HttpStatusCode.Unauthorized;
        check(Fails(() => Generate()), "authentication errors never quote service bodies");
        fake.Status = HttpStatusCode.OK;
        check(Fails(() => Generate()), "reject non-JSON output safely");
        fake.Reply = """{"choices":[{"message":{"content":"短"},"finish_reason":"length"}]}""";
        check(Fails(() => Generate()), "never adopt truncated output as complete");
        fake.Streaming = true;
        client = new ChatApiClient(address, "", true, fake);
        string Delta(string text) => "data: " + JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = text } } } }) + "\r\n\r\n";
        fake.Reply = ": comment\r\n" + Delta("浪") + Delta("潮🌊") + "data: [DONE]\n\n";
        deltas.Clear();
        check(Generate() == "浪潮🌊" && deltas.ToString() == "浪潮🌊" && fake.Auth == null, "SSE and optional anonymous access");
        fake.Reply = Delta("未完成");
        check(Fails(() => Generate()), "interrupted stream is incomplete");
        deltas.Clear();
        client = new ChatApiClient(address, new string('k', 180), true, fake);
        check(Fails(() => Generate()) && deltas.ToString() == "未完成", "long keys do not delay ordinary deltas until completion");
        client = new ChatApiClient(address, secret, true, fake);
        deltas.Clear(); fake.Reply = Delta("fake-se") + Delta("cret-abc") + "data: [DONE]\n\n";
        check(Fails(() => Generate()) && !deltas.ToString().Contains(secret), "block echoed keys split over events");
        fake.Wait = true;
        using var stop = new CancellationTokenSource(75);
        try { Generate(stop.Token); check(false, "cancelled request"); }
        catch (OperationCanceledException) { check(stop.IsCancellationRequested, "propagate stop to HTTP transport"); }

        var profile = new ApiProfile("first", "测试", address, ["one", "two"], false);
        var session = new ApiSession(profile, client);
        var settings = new UserSettings { ApiProfiles = [profile, profile with { Id = "second" }] };
        var serialized = JsonSerializer.Serialize(settings);
        check(!serialized.Contains(secret) && JsonSerializer.Deserialize<UserSettings>(serialized)!.ApiProfiles.Count == 2,
            "multiple profiles persist without passwords");
        var editor = new ApiSettingsWindow(settings.ApiProfiles, profile.Id);
        editor.KeyBox.Password = secret;
        editor.Profiles.SelectedIndex = 1;
        check(editor.KeyBox.Password.Length == 0, "switching profiles clears the password");
        editor.KeyBox.Password = secret;
        editor.AddressBox.Text = "https://changed.invalid";
        check(editor.KeyBox.Password.Length == 0, "changing host clears the password");
        editor.NameBox.Text = "自定义";
        editor.ModelsBox.Text = " alpha,beta，alpha\r\n gamma ";
        editor.KeyBox.Password = secret;
        var draft = editor.CreateSession();
        check(draft.Profile.Models.SequenceEqual(["alpha", "beta", "gamma"]) && !JsonSerializer.Serialize(draft.Profile).Contains(secret),
            "API settings normalize model IDs, client secrets stay separate");
        editor.NameBox.Text = secret;
        check(Fails(() => editor.CreateSession()), "prevent accidental credentials in saved fields");
        editor.Close();

        var window = new MainWindow(null);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var history = (List<ChatRecord>)typeof(MainWindow).GetField("_chat", flags)!.GetValue(window)!;
        history.Add(new ChatRecord { Role = "assistant", Text = "codex-history" });
        history.Add(new ChatRecord { Role = "assistant", Text = "api-history", ServiceId = session.ServiceId });
        string Build() => (string)typeof(MainWindow).GetMethod("BuildRequest", flags)!.Invoke(window, ["继续"])!;
        check(Build().Contains("codex-history") && !Build().Contains("api-history"), "legacy Codex remains default");
        window.SelectService(session);
        var picker = (ComboBox)window.FindName("ModelPicker");
        check(picker.Items.Count == 2 && picker.IsEnabled && Build().Contains("api-history") && !Build().Contains("codex-history"),
            "custom service models and isolated conversation history");
        window.SelectService(new ApiSession(profile with { Id = "second" }, client));
        check(!Build().Contains("api-history"), "same endpoint different profile has isolated history");
        window.SelectService(new ApiSession(profile, new ChatApiClient("https://changed.invalid", "", false)));
        check(!Build().Contains("api-history"), "editing endpoint isolates conversation history");
        window.SelectService(null);
        check(!picker.IsEnabled && Build().Contains("codex-history") && !Build().Contains("api-history"), "switching back to Codex is offline");
    }
}
