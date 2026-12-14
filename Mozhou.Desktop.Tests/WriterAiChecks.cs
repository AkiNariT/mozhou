using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class WriterAiChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string task = "请续写夜航钥匙的下落";
        var chapter = new NovelEntry { Title = "第二章", Content = new string('夜', 39000) + "成长的章末" };
        var earlier = new NovelEntry { Title = "旧港", Content = "do-not-send" + new string('山', 8000) + "夜航钥匙藏在灯塔里。" };
        var book = new NovelProject { Entries = [
            earlier, chapter,
            new NovelEntry { Kind = "memory", Title = "夜航钥匙", Content = "钥匙不能交给人类。" },
            new NovelEntry { Kind = "world", Title = "夜航钥匙", Content = "设定不应传出" },
            new NovelEntry { Kind = "note", Title = "夜航钥匙", Content = "灵感不应传出" }
        ]};
        string Ask(bool recall) => ProjectContent.BuildPrompt(book, chapter, task, false, [(false, new string('答', 12500))], recall);
        var local = Ask(false);
        check(!local.Contains("灯塔") && !local.Contains("交给人类"), "other chapters and memories require opt-in");
        var withRecall = Ask(true);
        check(withRecall.Contains("旧港") && withRecall.Contains("藏在灯塔") && !withRecall.Contains("do-not-send"), "recall finds a passage near the end of a different chapter and names its source");
        check(withRecall.Contains("钥匙不能交给人类") && !withRecall.Contains("不应传出"), "relevant saved memory is recalled without private notes or unchecked settings");
        check(withRecall.Length <= 24000 && withRecall.Contains("成长的章末") && withRecall.EndsWith(task), "recall shares the context cap while retaining continuation and task");
        check(ProjectContent.BuildPrompt(book, chapter, task, true, null, true).Contains("设定不应传出"), "selected settings can be recalled even with a long current entry");
        check(!ProjectContent.BuildPrompt(book, null, new string('字', 4000) + "夜航钥匙", false, null, true).Contains("藏在灯塔"), "discarded instruction suffix cannot cause cross-chapter retrieval");
        var eventBook = new NovelProject { Entries = [new NovelEntry { Kind = "timeline", Title = "重逢", Group = "北境历十年" },
            new NovelEntry { Kind = "chapter", Title = "异乡", Content = "他名叫𠀀，重回故乡。" }] };
        check(ProjectContent.BuildPrompt(eventBook, null, "重逢", true, null, true).Contains("北境历十年"),
            "timeline dates remain searchable when the event has a title but no body");
        check(ProjectContent.BuildPrompt(eventBook, null, "𠀀", false, null, true).Contains("重回故乡"),
            "a literal rare Han character is searchable even when represented by a surrogate pair");
        var snippet = "沈澜是修船师。雾港终年积雪。";
        var request = FactExtraction.Prepare(chapter, snippet);
        check(request.Prompt.Contains(snippet) && !request.Prompt.Contains("成长的章末") && !request.Prompt.Contains("旧港"), "extraction sends only the chosen selection without chat or unrelated passages");
        var longRequest = FactExtraction.Prepare(chapter, "");
        check(longRequest.Clipped && longRequest.Prompt.Length <= 24000 && !longRequest.Prompt.Contains("成长的章末"), "long extraction shows a capped prefix before sending");
        const string answer = """
            [
                {"kind":"character","title":"沈澜","content":"修船师","quote":"沈澜是修船师"},
                {"kind":"character","title":"沈澜","content":"重复项","quote":"沈澜是修船师"},
                {"kind":"world","title":"雾港","content":"常年有积雪","quote":"雾港终年积雪"},
                {"kind":"memory","title":"沈澜的工作","content":"会修船","quote":"修船师"},
                {"kind":"world","title":"夜航钥匙","content":"不应覆盖","quote":"雾港终年积雪"},
                {"kind":"chapter","title":"非法条目","content":"正文","quote":"雾港终年积雪"},
                {"kind":"character","title":"虚构引文","content":"无依据","quote":"原文不存在"}
            ]
            """;
        var facts = FactExtraction.Parse("```json\n" + answer + "\n```", request, book);
        check(facts.Count == 3 && facts.Select(x => x.Kind).SequenceEqual(["character", "world", "memory"]), "fact parser filters duplicates, existing titles, unsupported kinds and unverifiable quotes");
        check(book.Entries.Count == 5, "AI preview alone never mutates the project");
        string? transmitted = null;
        IReadOnlyList<ExtractedFact>? chosen = null;
        var review = new FactExtractionWindow(book, request, "选中文字",
            (prompt, _) => { transmitted = prompt; return Task.FromResult(answer); },
            items => { chosen = items; return false; });
        try
        {
            CheckBox First() => (CheckBox)review.Candidates.Children[0];
            check(transmitted == null && review.Preview.Text == request.Prompt && !review.ImportAction.IsEnabled,
                "extraction preview builds without sending or accepting any data");
            review.ExtractAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(transmitted == request.Prompt && review.Candidates.Children.Count == 3 && !review.ImportAction.IsEnabled,
                "the exact preview is sent after approval and no result is preselected");
            First().IsChecked = true;
            review.ImportAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(chosen?.Single().Title == "沈澜" && review.ImportAction.IsEnabled && review.Status.Text.Contains("未写入"),
                "the review dialog submits only approved rows and keeps them on a rejected save");
        }
        finally { review.Close(); }
        var draft = book.CreateSaveSnapshot();
        var added = FactExtraction.Append(draft, chapter, [facts[0], facts[2]]);
        check(added.Count == 2 && draft.Entries.Count == 7 && !draft.Entries.Any(e => e.Title == "雾港"), "only checked characters and memories are added to a separate candidate");
        check(added[0].Content == "修船师" && added[0].Summary.Contains("沈澜是修船师") && added[0].Summary.Contains(chapter.Title), "accepted facts preserve the original quote and chapter reference");
        check(FactExtraction.Append(draft, chapter, [facts[0]]).Count == 0, "duplicate imports cannot overwrite a character");
        check(FactExtraction.Parse("[]", request, book).Count == 0, "empty extraction is handled without any write");
        try { FactExtraction.Parse("[{bad", request, book); check(false, "malformed model output was accepted"); }
        catch (InvalidDataException) { check(true, "malformed model output is rejected"); }
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "recall-" + Guid.NewGuid().ToString("N") + ".mozhou");
        using var writer = new ProjectStore(path);
        writer.Save(draft);
        var w = new MainWindow(null);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string method, params object[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(w, args);
        try
        {
            Call("OpenFolder", path);
            var include = (CheckBox)w.FindName("IncludeRecall");
            check(include.IsChecked == false, "recall is disabled on book open");
            include.IsChecked = true;
            string Build() => (string)Call("BuildRequest", "沈澜的工作是什么")!;
            check(Build().Contains("会修船"), "accepted memory survives reopening the book and can be retrieved in a prompt");
            var source = (NovelEntry)typeof(MainWindow).GetField("_selected", flags)!.GetValue(w)!;
            check(w.SaveExtractedFacts(source, [facts[1]]) && writer.Load().Entries.Any(x => x.Kind == "world" && x.Title == "雾港"),
                "approved setting goes through the shared save and is persisted as editable world data");
            check(!w.SaveExtractedFacts(source, [facts[1]]), "a stale extraction source cannot be committed again");
            var other = Path.Combine(Path.GetDirectoryName(path)!, "other-" + Guid.NewGuid().ToString("N") + ".mozhou");
            using var second = new ProjectStore(other); second.Save(new NovelProject());
            Call("OpenFolder", other);
            check(include.IsChecked == false && !Build().Contains("会修船"), "switching books resets recall consent and never reuses another book's memory");
        }
        finally { w.Close(); }
    }
}
