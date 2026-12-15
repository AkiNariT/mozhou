using System.Net;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Mozhou.Codex;
using Mozhou.Core;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static void AiPanelChecks(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "ai-panel.mozhou");
        var book = new NovelProject { Entries = [ProjectContent.CreateEntry("chapter")] };
        using (var writer = new ProjectStore(path)) writer.Save(book);
        var ui = new MainWindow(root);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        T Get<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(ui)!;
        object? Call(string name, params object[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(ui, args);
        void Run(string name, params object[] args) => Wait((Task)Call(name, args)!);
        bool Busy() => Get<CancellationTokenSource?>("_aiPending") != null;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        ui.Show();
        Dispatcher.UIThread.RunJobs();
        Run("OpenPath", path, false);
        Click(Get<Button>("_chatToggle"));
        var history = Get<AiHistory>("_aiHistory");
        var prompt = Get<TextBox>("_aiPrompt");
        var send = Get<Button>("_aiSend");
        var cards = Get<StackPanel>("_aiCards");
        Check(Get<Control>("_assistant").IsVisible && !send.IsEnabled && cards.Children.Count == 1,
            "AI 面板 · 打开时不自动连接服务");

        // Use an in-process handler, never a network endpoint or a real account.
        const string address = "https://test.example.invalid";
        var handler = new AiPanelHandler();
        var client = new ChatApiClient(address, "", false, handler);
        var session = new ApiSession(new ApiProfile("test", "内存模拟", address, ["sample"], false), client);
        typeof(MainWindow).GetField("_aiApi", flags)!.SetValue(ui, session);
        Call("SetAiModels", new[] { new CodexModel("sample", "样例", true) }, null!);

        void Send(string text, int hitCount)
        {
            prompt.Text = text;
            Click(send);
            Until(() => ui.OwnedWindows.Any());
            var dialog = ui.OwnedWindows.Single();
            var controls = dialog.GetLogicalDescendants().ToList();
            Check(handler.Hits == hitCount &&
                controls.OfType<TextBox>().Any(t => t.IsReadOnly && t.Text?.Contains(text) == true) &&
                controls.OfType<TextBlock>().Any(t => t.Text?.Contains(address) == true),
                $"AI 面板 · 第 {hitCount + 1} 次发送前明确核对目的地址及内容");
            Click(controls.OfType<Button>().Single(b => Equals(b.Content, "确认发送")));
            Until(() => !ui.OwnedWindows.Any());
        }

        Send("第一条消息", 0);
        Until(() => !Busy());
        Check(history.Rows.Count == 2 && history.Rows[^1] is { Text: "冬天", Complete: true },
            "AI 面板 · 成功回答成为可采用内容");
        Send("第二条消息", 1);
        Until(() => handler.Hits == 2);
        Check(Busy() && !(bool)Call("CanSwitch")!, "AI 面板 · 生成途中不允许切书");
        Click(Get<Button>("_aiStop"));
        Until(() => !Busy());
        Check(history.Rows.Count == 4 && !history.Rows[^1].Complete && !history.Rows[^2].Complete,
            "AI 面板 · 取消后问题和回答均标为未完成");
        using (var copy = new ProjectStore(path))
        {
            copy.Load();
            var saved = new AiHistory();
            saved.Load(copy.ReadChat());
            Check(saved.Rows.Count == 4 && saved.Rows[1].Text == "冬天" && !saved.Rows[^1].Complete,
                "AI 面板 · 成功和中断对话都写入当前书稿");
        }

        var settings = (Task)Call("OpenApiSettings")!;
        Until(() => ui.OwnedWindows.Any());
        var config = ui.OwnedWindows.Single();
        var fields = config.GetLogicalDescendants().OfType<TextBox>().ToArray();
        var key = fields.Single(b => b.PasswordChar != '\0');
        key.Text = "dummy-value-only";
        fields.Single(b => b.Watermark?.StartsWith("https", StringComparison.Ordinal) == true).Text = address;
        Check(key.Text == "", "AI 面板 · 变更地址后清除临时密钥");
        config.Close(false);
        Wait(settings);

        prompt.Text = "只属于这本书的草稿";
        Get<CheckBox>("_aiRecall").IsChecked = true;
        Run("BackToShelf");
        prompt.Undo();
        Check(history.Rows.Count == 0 && cards.Children.Count == 0 && string.IsNullOrEmpty(prompt.Text) &&
            Get<CheckBox>("_aiRecall").IsChecked == false && Get<ApiSession?>("_aiApi") == null,
            "AI 面板 · 回书架清空控件、会话、输入撤销和检索状态");
        ui.Close();
        Until(() => !ui.IsVisible);
    }

    private sealed class AiPanelHandler : HttpMessageHandler
    {
        internal int Hits;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Interlocked.Increment(ref Hits) > 1) await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"冬天"}}]}""", Encoding.UTF8, "application/json")
            };
        }
    }
}
