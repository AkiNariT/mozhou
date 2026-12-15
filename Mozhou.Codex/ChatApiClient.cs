using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

[assembly: InternalsVisibleTo("Mozhou.Desktop.Tests")]
[assembly: InternalsVisibleTo("Mozhou.Mac.Tests")]

namespace Mozhou.Codex;

/// <summary>One endpoint and credential per explicit activation. No discovery, shared headers or retries.</summary>
public sealed class ChatApiClient
{
    private const int MaxResponse = 8 * 1024 * 1024;
    private readonly string _key;
    private readonly bool _stream;
    private readonly HttpMessageHandler? _testTransport;
    public Uri Endpoint { get; }

    public ChatApiClient(string address, string key, bool stream) : this(address, key, stream, null) { }

    internal ChatApiClient(string address, string key, bool stream, HttpMessageHandler? transport)
    {
        Endpoint = ResolveEndpoint(address);
        if (key.Length > 2048 || key.Any(c => c < '!' || c > '~'))
            throw new ArgumentException("密钥只能包含可打印的英文字符，不能有空格或换行。");
        _key = key;
        _stream = stream;
        _testTransport = transport;
    }

    public static Uri ResolveEndpoint(string address)
    {
        if (string.IsNullOrEmpty(address) || address.Length > 512 || address.IndexOfAny(['\\','?','#','@']) >= 0 ||
            address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.Scheme is not ("https" or "http"))
            throw new ArgumentException("请输入 HTTPS 地址，不含用户信息、密钥、查询参数或片段。");
        if (uri.Scheme == "http" && !uri.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            !(IPAddress.TryParse(uri.IdnHost, out var ip) && IPAddress.IsLoopback(ip)))
            throw new ArgumentException("仅本机回环地址允许 HTTP，远程服务请使用 HTTPS。");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length == 0) path = "/v1";
        if (!path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) path += "/chat/completions";
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + path);
    }

    public async Task<string> GenerateAsync(string prompt, string model, Action<string>? onDelta, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("请选择模型。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        try
        {
            using var http = new HttpClient(_testTransport ?? new HttpClientHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = !Endpoint.IsLoopback
            }, disposeHandler: _testTransport == null) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
            if (_key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                model, messages = new[] { new { role = "user", content = prompt } }, stream = _stream
            }), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                var hint = code switch
                {
                    >= 300 and < 400 => "已阻止重定向，请核对最终地址。",
                    401 or 403 => "请检查 API 密钥及模型权限。",
                    404 => "请检查地址和模型名。",
                    429 => "请求过于频繁或额度不足。",
                    _ => "请检查服务状态、模型名和流式选项。"
                };
                throw new ResponseError($"API 请求失败（HTTP {code}）。{hint}");
            }
            if (response.Content.Headers.ContentLength > MaxResponse) throw TooLarge();
            var events = string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var reader = new StreamReader(input, new UTF8Encoding(false, true));
            var reply = new Reply(_key, onDelta);
            var chars = new char[4096];
            var buffer = new StringBuilder();
            int total = 0, count;
            while ((count = await reader.ReadAsync(chars.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if ((total += count) > MaxResponse) throw TooLarge();
                if (!events) { buffer.Append(chars, 0, count); continue; }
                for (var i = 0; i < count; i++)
                {
                    if (chars[i] != '\n') { buffer.Append(chars[i]); continue; }
                    reply.Event(buffer.ToString().Trim());
                    buffer.Clear();
                    if (reply.Done) break;
                }
                if (reply.Done) break;
            }
            token.ThrowIfCancellationRequested();
            if (!events) reply.Parse(buffer.ToString(), false);
            else if (buffer.Length > 0) reply.Event(buffer.ToString().Trim());
            return reply.Finish();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (OperationCanceledException) { throw new InvalidOperationException("API 响应超时，请稍后重试。"); }
        catch (ResponseError error) { throw new InvalidOperationException(error.Message); }
        catch (JsonException) { throw new InvalidOperationException("API 响应格式错误，请检查 Chat Completions 地址和流式选项。"); }
        // Transport exceptions can include untrusted headers, response text or request details.
        catch (Exception) { throw new InvalidOperationException("API 请求未完成，请检查网络、证书和服务地址。"); }
    }

    private sealed class ResponseError(string message) : Exception(message) { }
    private static ResponseError TooLarge() => new("API 响应过大，已中止接收。");

    private sealed class Reply(string key, Action<string>? output)
    {
        private readonly StringBuilder _answer = new();
        private int _sent;
        private bool _finished;
        internal bool Done { get; private set; }

        internal void Event(string line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) return;
            var data = line[5..].Trim();
            if (data == "[DONE]") { Done = true; return; }
            if (data.Length > 0) Parse(data, true);
        }

        internal void Parse(string json, bool streaming)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out _) || !root.TryGetProperty("choices", out var choices))
                throw new ResponseError("API 未返回有效回答，请检查模型与请求参数。");
            if (choices.GetArrayLength() == 0) return; // Optional usage packet.
            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var reason) && reason.GetString() is { Length: > 0 } value)
            {
                if (value != "stop") throw new ResponseError("回答被截断或服务提前停止，请缩短请求后重试。");
                _finished = true;
            }
            if (!streaming) _finished = true; // A complete JSON document, even if the server omitted finish_reason.
            if (!choice.TryGetProperty(streaming ? "delta" : "message", out var message) ||
                !message.TryGetProperty("content", out var content) || content.GetString() is not { Length: > 0 } text) return;
            if (_answer.Length + text.Length > 1_000_000) throw TooLarge();
            _answer.Append(text);
            // Hold the possible prefix of an echoed credential between SSE events.
            var pending = _answer.ToString(_sent, _answer.Length - _sent);
            if (key.Length > 0 && pending.Contains(key, StringComparison.Ordinal))
                throw new ResponseError("响应含有密钥，已阻止显示和保存。");
            var safe = pending.Length;
            for (int overlap = Math.Min(key.Length - 1, pending.Length); overlap > 0; overlap--)
            {
                if (!pending.AsSpan().EndsWith(key.AsSpan(0, overlap), StringComparison.Ordinal)) continue;
                safe -= overlap;
                break;
            }
            if (safe > 0 && char.IsHighSurrogate(pending[safe - 1])) safe--;
            if (safe > 0) { output?.Invoke(pending[..safe]); _sent += safe; }
        }

        internal string Finish()
        {
            if (!Done && !_finished) throw new ResponseError("API 响应提前中断，请检查服务或流式设置。");
            var text = _answer.ToString();
            if (string.IsNullOrWhiteSpace(text)) throw new ResponseError("API 未返回文字。");
            if (_sent < text.Length) output?.Invoke(text[_sent..]);
            return text;
        }
    }
}
