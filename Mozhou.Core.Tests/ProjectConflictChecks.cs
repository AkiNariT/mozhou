using Mozhou.Core;

internal static class ProjectConflictChecks
{
    internal static IEnumerable<(string Name, Action<string> Test)> Cases
    {
        get
        {
            foreach (var format in new[] { "book.mozhou", "legacy" })
            {
                yield return ($"{format}: a stale restore cannot roll back a newer save", dir =>
                {
                    var path = Path.Combine(dir, format);
                    using var writer = new ProjectStore(path);
                    var manuscript = new NovelProject { Title = "V1" };
                    writer.Save(manuscript);
                    using var stale = new ProjectStore(path);
                    var draft = stale.Load();
                    manuscript.Title = "V2"; writer.Save(manuscript);
                    draft.Title = "local draft";
                    Conflict(() => stale.RestorePrevious());
                    Assert(writer.Load().Title == "V2" && draft.Title == "local draft", "restore lost a draft");
                    Assert(writer.RestorePrevious().Title == "V1", "up-to-date restore was blocked");
                });
                yield return ($"{format}: stale chat cannot overwrite an initially absent transcript", dir =>
                {
                    var path = Path.Combine(dir, format);
                    using var first = new ProjectStore(path);
                    first.Save(new NovelProject());
                    using var second = new ProjectStore(path);
                    second.Load(); first.ReadChat(); second.ReadChat();
                    first.SaveChat("[1]"u8.ToArray());
                    Conflict(() => second.SaveChat("[2]"u8.ToArray()));
                    Assert(second.ReadChat()!.AsSpan().SequenceEqual("[1]"u8), "first chat was overwritten");
                    first.SaveChat("[3]"u8.ToArray());
                    Conflict(() => second.SaveChat("[4]"u8.ToArray()));
                    Assert(second.ReadChat()!.AsSpan().SequenceEqual("[3]"u8), "updated chat was overwritten");
                });
                yield return ($"{format}: same-book manuscript edits permit chat and draft rescue", dir =>
                {
                    var path = Path.Combine(dir, format);
                    using var first = new ProjectStore(path);
                    var manuscript = new NovelProject { Title = "V1" };
                    first.Save(manuscript);
                    using var second = new ProjectStore(path);
                    var draft = second.Load(); second.ReadChat();
                    manuscript.Title = "V2"; first.Save(manuscript);
                    draft.Title = "my draft";
                    second.SaveChat("[5]"u8.ToArray());
                    var copy = Path.Combine(dir, "draft.mozhou");
                    second.SaveDocumentCopy(copy, draft);
                    using var recovered = new ProjectStore(copy);
                    Assert(recovered.Load().Title == "my draft" && recovered.ReadChat()!.AsSpan().SequenceEqual("[5]"u8), "lost dirty draft or chat");
                    Assert(first.Load().Title == "V2", "rescue replaced the source");
                });
                foreach (var operation in new[] { "read chat", "save chat", "backup", "copy" })
                    yield return ($"{format}: {operation} rejects a different book at the same path", dir =>
                    {
                        var path = Path.Combine(dir, format);
                        using var old = new ProjectStore(path);
                        var draft = new NovelProject { Title = "A" };
                        old.Save(draft); old.ReadChat();
                        var moved = Path.Combine(dir, "moved");
                        if (old.IsDocument) File.Move(path, moved); else Directory.Move(path, moved);
                        using var replacement = new ProjectStore(path);
                        var other = new NovelProject { Title = "B" };
                        replacement.Save(other); other.Title = "B2"; replacement.Save(other);
                        var zip = Path.Combine(dir, "book.zip");
                        var copy = Path.Combine(dir, "copy.mozhou");
                        switch (operation)
                        {
                            case "read chat": Conflict(() => old.ReadChat()); break;
                            case "save chat": Conflict(() => old.SaveChat("[1]"u8.ToArray())); break;
                            case "backup": Conflict(() => old.CreateBackup(zip)); break;
                            case "copy": Conflict(() => old.SaveDocumentCopy(copy, draft)); break;
                        }
                        Assert(replacement.Load().Title == "B2" && replacement.ReadChat() == null, "replacement changed");
                        Assert(!File.Exists(zip) && !File.Exists(copy), "published mixed source data");
                    });
            }
            yield return ("A long Chinese destination supports new documents and complete rescue copies", dir =>
            {
                var length = Math.Max(6, 220 - dir.Length - 1 - ".mozhou".Length);
                var original = Path.Combine(dir, new string('甲', length) + ".mozhou");
                var target = Path.Combine(dir, new string('乙', length) + ".mozhou");
                using var store = new ProjectStore(original);
                var manuscript = new NovelProject { Title = "saved" };
                store.Save(manuscript);
                manuscript.Title = "draft";
                store.SaveDocumentCopy(target, manuscript);
                using var copy = new ProjectStore(target);
                Assert(copy.Load().Title == "draft" && store.Load().Title == "saved", "draft copy did not round-trip");
                Assert(Directory.GetFiles(dir).Length == 2, "staging files leaked");
            });
        }
    }

    private static void Conflict(Action action)
    {
        try { action(); } catch (ConflictException) { return; }
        throw new Exception("Expected ConflictException");
    }

    private static void Assert(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
}
