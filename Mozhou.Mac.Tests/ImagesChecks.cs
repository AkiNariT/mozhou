using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.LogicalTree;
using Mozhou.Core;
using SkiaSharp;
using Path = System.IO.Path;

namespace Mozhou.Mac.Tests;

internal static partial class Program
{
    private static void GraphImageTests()
    {
        var people = Enumerable.Range(0, 4).Select(i => new NovelEntry { Kind = "character", Title = $"人物 {i}" }).ToArray();
        var project = new NovelProject { Entries = [.. people] };
        CharacterRelation Edge(int a, int b, string label) =>
            new() { FromId = people[a].Id, ToId = people[b].Id, Label = label, Note = "第四章" };
        project.Relations = [Edge(0, 1, "信任"), Edge(1, 0, "提防"), Edge(0, 1, "并肩"), Edge(1, 2, "好友")];
        var view = new GraphCanvas();
        var nodes = (Canvas)((ScrollViewer)view.Content!).Content!;
        view.Draw(new NovelProject());
        Check(nodes.Children.OfType<TextBlock>().Any(), "Empty graph gives instructions");
        MainWindow.ArrangePeople(people);
        Check(people.Select(p => (p.X, p.Y)).Distinct().Count() == 4, "Automatic layout separates cards");
        var large = Enumerable.Range(0, 25).Select(i => new NovelEntry { Kind = "character" }).ToArray();
        MainWindow.ArrangePeople(large);
        Check(large.Select(p => (p.X, p.Y)).Distinct().Count() == 25 && large[0].Y < large[^1].Y,
            "Large casts use a grid with unique card positions");
        view.Draw(project);
        var lines = nodes.Children.OfType<Canvas>().Single();
        Check(nodes.Children.OfType<Border>().Count() == 4 && lines.Children.OfType<Polygon>().Count() == 4,
            "All characters and directed edges are represented");
        Check(lines.Children.OfType<Avalonia.Controls.Shapes.Path>().Take(3).Select(p => p.Data!.Bounds).Distinct().Count() == 3,
            "Opposite and parallel edges use different lanes");
        view.Draw(project, people[0].Id);
        Check(nodes.Children.OfType<Border>().Count() == 2 && lines.Children.OfType<Polygon>().Count() == 3,
            "Focused graph only includes a character and direct neighbors");
        people[0].X = double.NaN; people[1].Y = double.PositiveInfinity;
        people[2].X = double.MaxValue; people[3].Y = -10;
        project.Relations[0].Color = "bad-color";
        view.Draw(project);
        Check(nodes.Children.OfType<Border>().All(b => Canvas.GetLeft(b) is >= 20 and <= 12000 &&
            Canvas.GetTop(b) is >= 20 and <= 12000), "Bad coordinates and colors cannot break graph rendering");
        var crowded = new NovelProject { Entries = [.. people] };
        foreach (var person in people) { person.X = person.Y = 80; }
        for (int i = 0; i < 36; i++) crowded.Relations.Add(Edge(i % 4, (i + 1) % 4, $"关系 {i}"));
        view.Draw(crowded);
        var rects = lines.Children.OfType<Border>().Select(label =>
            new Rect(new Point(Canvas.GetLeft(label), Canvas.GetTop(label)), label.DesiredSize)).ToArray();
        Check(rects.Length == 36 && !rects.Where((rect, i) => rects.Skip(i + 1).Any(r => r.Intersects(rect))).Any(),
            "Crowded labels do not overlap");
        Check(rects.All(r => r.Right < nodes.Width && r.Bottom < nodes.Height && !r.Intersects(new Rect(80, 80, 170, 90))) &&
              lines.Children.OfType<Line>().Any(), "Displaced labels stay reachable and attached to their edges");
        view.ClearBook();
        Check(nodes.Children.Count == 0 && lines.Children.Count == 0, "Closing the graph clears all views");
        MainWindow.ArrangePeople(people);
        var looks = new[] { new EntryImage { LookName = "外出 ", Hairstyle = "短发", Outfit = "风衣" },
            new EntryImage { LookName = " 外出", Hairstyle = "短发", Outfit = "礼服" } };
        Check(ImagesGallery.SharedTraits(looks, "外出") == ("短发", ""), "Look groups inherit common traits only");
        var gallery = new ImagesGallery();
        var range = ImagesGallery.VisibleRange(176 * 50, 640, 200);
        Check(range == (49, 55) && ImagesGallery.VisibleRange(0, 640, 1) == (0, 1),
            "Gallery limits thumbnails to viewport plus one on either side");
        var temp = Directory.CreateTempSubdirectory("mozhou-ref-");
        try
        {
            string Source(string file) => Path.Combine(temp.FullName, file);
            var png = Source("发型.png"); var jpeg = Source("服装.jpg"); var bmp = Source("图.bmp"); var gif = Source("动画.gif");
            using (var pixels = new SKBitmap(480, 240))
            {
                pixels.Erase(SKColors.Crimson);
                using var image = SKImage.FromBitmap(pixels);
                using var p = image.Encode(SKEncodedImageFormat.Png, 100);
                using var j = image.Encode(SKEncodedImageFormat.Jpeg, 95);
                File.WriteAllBytes(png, p.ToArray()); File.WriteAllBytes(jpeg, j.ToArray());
            }
            File.WriteAllBytes(bmp, Convert.FromHexString("424D3A0000000000000036000000280000000100000001000000010018000000000004000000000000000000000000000000000000000000FF00"));
            File.WriteAllBytes(gif, Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAkQBADs="));
            using (var thumb = ImagesCodec.Load(png))
            using (var full = ImagesCodec.Load(jpeg, ImagesCodec.Preview))
                Check(thumb.PixelSize == new PixelSize(360, 180) && full.PixelSize == new PixelSize(480, 240),
                    "Preview and thumbnail respect the source aspect ratio and size limits");
            var giant = File.ReadAllBytes(bmp);
            BitConverter.GetBytes(10000).CopyTo(giant, 18);
            BitConverter.GetBytes(4001).CopyTo(giant, 22);
            var huge = Source("大图.bmp");
            File.WriteAllBytes(huge, giant);
            bool limited = false;
            try { ImagesCodec.Validate(huge); }
            catch (InvalidDataException) { limited = true; }
            Check(limited, "Oversized source dimensions are rejected without allocating all pixels");
            string location = Source("图文互通.mozhou");
            using (var store = new ProjectStore(location))
            {
                var bad = Source("损坏.png");
                File.WriteAllBytes(bad, File.ReadAllBytes(png)[..16]);
                bool rejected = false;
                try { store.Images.ImportBatch([png, bad], ImagesCodec.Validate); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected && store.Images.EnumerateFiles().Count == 0, "One unreadable image rolls back the whole batch");
                using var stop = new CancellationTokenSource();
                var uiThread = Environment.CurrentManagedThreadId;
                var workerThread = -1;
                var cancelled = ImagesCodec.ImportAsync(store.Images, [png,jpeg], stop.Token, _ =>
                {
                    workerThread = Environment.CurrentManagedThreadId;
                    stop.Cancel();
                });
                try { Wait(cancelled); } catch (OperationCanceledException) { }
                Check(cancelled.IsCanceled && workerThread != uiThread && store.Images.EnumerateFiles().Count == 0,
                    "Cancelling a background image import rolls back the staged images");
                var broken = ImagesCodec.ImportAsync(store.Images, [png,bad], CancellationToken.None);
                try { Wait(broken); } catch (InvalidDataException) { }
                Check(broken.IsFaulted && store.Images.EnumerateFiles().Count == 0, "Background imports retain atomic validation");
                var batch = ImagesCodec.ImportAsync(store.Images, [png,jpeg,bmp,gif], CancellationToken.None);
                Wait(batch);
                var imported = batch.Result;
                var preview = ImagesCodec.PreviewAsync(store.Images, imported[0], CancellationToken.None);
                Wait(preview);
                using (var loaded=preview.Result)
                    Check(loaded.PixelSize==new PixelSize(480,240),"Full previews load via the shared decoder queue");
                Check(imported.Count == 4, "PNG, JPEG, BMP and GIF decode from staged files");
                imported[0].LookName = "初登场"; imported[0].Hairstyle = "短发"; imported[0].Outfit = "风衣";
                people[0].Images.AddRange(imported);
                gallery.SetEntry(store.Images, people[0]);
                var filters = gallery.GetLogicalDescendants().OfType<ComboBox>().ToArray();
                Check(filters.Length == 3, "Character gallery offers look, hairstyle and outfit filters");
                filters[0].SelectedIndex = 2;
                Check(gallery.ImportLook() == ("初登场", "短发", "风衣"), "Import inherits the active look's shared traits");
                filters[1].SelectedIndex = 1;
                Check(gallery.ImportLook() == ("初登场", "", "风衣"), "An explicitly blank trait overrides look inheritance");
                gallery.SetEntry(store.Images, people[1]);
                Check(gallery.ImportLook() == ("", "", ""), "Look filters are reset when switching characters");
                gallery.SetEntry(null, null);
                store.Save(project);
                people[0].Images.RemoveAt(0);
                store.Save(project);
            }
            using var reopened = new ProjectStore(location);
            Check(reopened.Load().Entries[0].Images.Count == 3, "Removing an image persists");
            var restored = reopened.RestorePrevious();
            var restoredImage = restored.Entries[0].Images[0];
            Check((restoredImage.LookName, restoredImage.Hairstyle, restoredImage.Outfit) == ("初登场", "短发", "风衣")
                  && File.ReadAllBytes(reopened.Images.ResolvePath(restoredImage)).SequenceEqual(File.ReadAllBytes(png)),
                "History restores the original bytes and full look information");
            Check(restored.Relations[1].FromId == people[1].Id && restored.Relations[1].ToId == people[0].Id &&
                  restored.Relations[1].Note == "第四章" && restored.Entries[2].X == people[2].X,
                "History preserves directed relationships, notes and card positions");
        }
        finally { temp.Delete(true); }
    }
}
