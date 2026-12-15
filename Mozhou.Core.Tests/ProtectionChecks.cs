using System.Text.Json;
using System.Text.Encodings.Web;
using Mozhou.Core;

internal static class ProtectionChecks
{
    static void Check(bool ok) { if (!ok) throw new InvalidOperationException("Recovery invariant failed"); }
    public static (string Name, Action<string> Test)[] Cases =>
    [
        ("Continuous typing has a separate draft, once saved only this session's draft is retired", dir =>
        {
            var filename = Path.Combine(dir, "工作.mozhou");
            var p = ProjectContent.CreateDemo();
            using var store = new ProjectStore(filename);
            store.Save(p);
            var guard = store.EnableProtection(dir, p);
            p.Entries[0].Content = "草稿🌸";
            guard.CheckpointAsync(p).GetAwaiter().GetResult();
            Check(guard.HasDraft && store.ListHistory().Count == 0);
            using var disk = new ProjectStore(filename);
            Check(disk.Load().Entries[0].Content != "草稿🌸");
            var second = disk.EnableProtection(dir, p);
            second.CheckpointAsync(p).GetAwaiter().GetResult();
            var draft = guard.Items().First();
            string outFile = Path.Combine(dir,"rescued.mozhou");
            draft.Recover(outFile);
            using var copy = new ProjectStore(outFile);
            Check(copy.Load().Entries[0].Content == "草稿🌸");
            bool refused = false;
            try { draft.Recover(filename); } catch (IOException) { refused = true; }
            Check(refused);
            store.Save(p);
            Check(guard.Items().Count(x => x.IsDraft) == 1 && guard.Items().Count(x => !x.IsDraft) == 1);
            Check(store.ListHistory().Count == 1);
        }),
        ("An independent checkpoint survives removal of the original, including its pictures and chat", dir =>
        {
            foreach (var suffix in new[] { ".mozhou", "-old" })
            {
                var source=Path.Combine(dir, "source"+suffix);
                var p=ProjectContent.CreateDemo();
                using var store=new ProjectStore(source);
                store.Save(p);
                store.SaveChat("[]"u8.ToArray());
                string image=Path.Combine(dir,"ref.png");
                File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP46mcOAAO2AXvHqDJsAAAAAElFTkSuQmCC"));
                p.Entries[0].Images.Add(store.Images.Import(image));
                var guard=store.EnableProtection(dir,p);
                store.Save(p);
                var file=guard.Items().Single();
                p.Title="编辑";
                store.Save(p);
                Check(guard.Items().Length==1);
                File.Delete(store.FilePath);
                var path=Path.Combine(dir,Guid.NewGuid()+".mozhou");
                file.Recover(path);
                using var result=new ProjectStore(path);
                var saved=result.Load();
                Check(saved.Title!="编辑" && saved.Id==p.Id && result.ReadChat()!.AsSpan().SequenceEqual("[]"u8));
                Check(File.ReadAllBytes(result.Images.ResolvePath(saved.Entries[0].Images.Single())).SequenceEqual(File.ReadAllBytes(image)));
            }
        }),
        ("A broken recovery folder does not invalidate a primary save or expose its draft to another path", dir =>
        {
            var p=ProjectContent.CreateDemo();
            var path=Path.Combine(dir,"one.mozhou");
            using var store=new ProjectStore(path);
            store.Save(p);
            var guard=store.EnableProtection(dir,p);
            File.WriteAllText(Path.Combine(dir,"Recovery"),"blocked");
            p.Title="更新"; store.Save(p);
            Check(guard.Warning!=null && store.Load().Title=="更新");
            File.Delete(Path.Combine(dir,"Recovery"));
            guard.CheckpointAsync(p).GetAwaiter().GetResult();
            using var alt=new ProjectStore(Path.Combine(dir,"else.mozhou"));
            alt.Save(p);
            Check(!alt.EnableProtection(dir,p).HasDraft && guard.HasDraft);
        }),
        ("Failed save keeps the recovery draft and a late worker cannot republish it after save", dir =>
        {
            var p=ProjectContent.CreateDemo();
            using var store=new ProjectStore(Path.Combine(dir,"one.mozhou"));
            store.Save(p);
            var guard=store.EnableProtection(dir,p);
            p.Entries[0].Content=new string('雨',200000);
            var writing=guard.CheckpointAsync(p);
            store.Save(p);
            writing.GetAwaiter().GetResult();
            Check(!guard.HasDraft);
            p.Entries[0].Content="第二次修改";
            guard.CheckpointAsync(p).GetAwaiter().GetResult();
            using (var other=new ProjectStore(store.Location))
            {
                var newer=other.Load();
                newer.Title="新版本";
                other.Save(newer);
            }
            try { store.Save(p); throw new Exception("conflict not detected"); }
            catch(ConflictException) { Check(guard.HasDraft); }
        }),
        ("Long unchanged chapters retain byte-exact serialization across changes, restores, reorder and special characters", dir =>
        {
            var p=ProjectContent.CreateDemo();
            using var store=new ProjectStore(Path.Combine(dir,"test.mozhou"));
            var options = new JsonSerializerOptions { WriteIndented=true, Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            string repeated=string.Concat(Enumerable.Repeat("📝\r\n中文\t\"\\𠮷",8192));
            p.Entries.Add(new NovelEntry {Content=repeated, LinkedIds=[repeated,repeated]});
            p.Entries.Add(new NovelEntry {Content=repeated});
            for(int i=0;i<4;i++)
            {
                p.Entries.Reverse();p.Entries[1].Content+="字";
                p.Entries[0].Tags=i+"⚓";
                store.Save(p);
                Check(new SingleFileDocument(store.Location).ReadFile("project.mozhou.json")!.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(p,options)));
                if(i==2) p=store.RestorePrevious();
            }
        })
    ];
}
