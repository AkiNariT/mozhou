using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    private readonly ImagesGallery _imageBar = new();
    private Window? _imagePreview;
    private NovelEntry? _previewOwner;

    private Control BuildGallery()
    {
        _imageBar.Add += () => Run(PickImages);
        _imageBar.Remove += image => Run(() => RemoveImage(image));
        _imageBar.EditLook += image => Run(() => EditImageLook(image));
        _imageBar.Preview += image => Run(() => ShowImage(image));
        DragDrop.SetAllowDrop(_imageBar, true);
        DragDrop.AddDragOverHandler(_imageBar, (_, e) =>
        {
            if (!e.DataTransfer.Contains(DataFormat.File)) return;
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(_imageBar, (_, e) =>
        {
            var files = e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().ToArray();
            if (files == null || files.Length == 0) return;
            e.Handled = true;
            Run(() => ImportImages(files));
        });
        return _imageBar;
    }

    private void RefreshGallery()
    {
        if (!InBook || !ReferenceEquals(_previewOwner, _entry)) _imagePreview?.Close();
        _imageBar.SetEntry(InBook ? _store.Images : null, InBook ? _entry : null);
    }

    private async Task PickImages()
    {
        var entry = _entry;
        if (!InBook || entry == null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加参考图 · 图片将随小说一起保存", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("PNG、JPEG、BMP、GIF")
            {
                Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif"],
                AppleUniformTypeIdentifiers = ["public.png", "public.jpeg", "com.microsoft.bmp", "com.compuserve.gif"]
            }]
        });
        try { if (_entry == entry) await ImportImages(files); }
        finally { foreach (var file in files) file.Dispose(); }
    }

    private async Task ImportImages(IReadOnlyList<IStorageFile> files)
    {
        var entry = _entry;
        if (!InBook || entry == null || files.Count == 0 || _transition || !CanSwitch() ||
            !await FlushAsync() || entry != _entry || !CanSwitch()) return;
        var paths = files.Select(file => file.TryGetLocalPath() ?? throw new InvalidDataException("请先把图片保存到本机。")).ToArray();
        var store = _store;
        var look = _imageBar.ImportLook();
        var images = await ImageJob("导入参考图", paths.Length, (token,progress) =>
            ImagesCodec.ImportAsync(store.Images,paths,token,progress));
        if (images == null || !ReferenceEquals(_store,store) || !_project.Entries.Contains(entry)) return;
        foreach (var image in images)
        {
            image.LookName = look.Look; image.Hairstyle = look.Hair; image.Outfit = look.Outfit;
        }
        entry.Images.AddRange(images);
        await SaveGallery(entry);
    }

    // Run() serializes toolbar commands, the transition guard blocks chapter changes
    // and saving while the background importer owns the store's pending image set.
    private async Task<T?> ImageJob<T>(string name,int count,Func<CancellationToken,Action<int>,Task<T>> start)
        where T : class
    {
        using var cancel = new CancellationTokenSource();
        bool finished=false;
        var enabled=_body.IsEnabled;
        Window? dialog=null;
        var bar=new ProgressBar { Minimum=0,Maximum=count,IsIndeterminate=count==1 };
        void Report(int n) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!finished) bar.Value=n;
        });
        _body.IsEnabled=false;
        _transition=true;
        try
        {
            var operation=start(cancel.Token,Report);
            if(await Task.WhenAny(operation,Task.Delay(250))!=operation)
            {
                dialog=Ui.Dialog(name,410,205);
                var label=Ui.Label($"{name} · {count} 张");
                void Stop()
                {
                    if (finished || operation.IsCompleted) return;
                    label.Text="正在取消，请等待当前图片处理结束…";
                    cancel.Cancel();
                }
                var stop=Ui.Button("取消",Stop);
                stop.IsCancel=true;
                dialog.Content=Ui.Column(label,bar,stop);
                dialog.Closing+=(_,e)=>{ if(!finished) { e.Cancel=true; Stop(); } };
                _=dialog.ShowDialog(this);
            }
            return await operation;
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested)
        {
            Status("已取消"+name);
            return null;
        }
        finally
        {
            finished=true;
            dialog?.Close();
            _transition=false;
            _body.IsEnabled=enabled;
            // A preview may span a pending debounce tick that stopped during the transition.
            if (InBook && _dirty && !_closing) _timer.Start();
        }
    }

    private async Task SaveGallery(NovelEntry entry)
    {
        entry.UpdatedAt = DateTimeOffset.Now;
        Changed();
        RefreshGallery();
        await FlushAsync();
    }

    private async Task RemoveImage(EntryImage image)
    {
        var entry = _entry;
        if (entry == null || !entry.Images.Contains(image) || !await FlushAsync() || _entry != entry) return;
        if (!await Ui.Confirm(this, $"从「{entry.Title}」移除参考图「{image.Title}」？历史版本使用的图片仍会保留。")) return;
        if (_entry != entry || !entry.Images.Remove(image)) return;
        _imagePreview?.Close();
        await SaveGallery(entry);
    }

    private async Task EditImageLook(EntryImage image)
    {
        var entry = _entry;
        if (entry?.Kind != "character" || !entry.Images.Contains(image) || !await FlushAsync() || _entry != entry) return;
        var dialog = Ui.Dialog("编辑造型", 490, 478);
        var name = new TextBox { Text = image.LookName, Watermark = "例如 入学第一天" };
        var hair = new TextBox { Text = image.Hairstyle, Watermark = "例如 长发、短发、马尾" };
        var outfit = new TextBox { Text = image.Outfit, Watermark = "例如 校服、便装、礼服" };
        var fields = Ui.Column(Ui.Label($"{entry.Title}  /  {image.Title}", 16, true));
        void AddField(string label, TextBox editor, IEnumerable<string> values, Action<string>? onPick = null)
        {
            var choices = ImagesGallery.DistinctValues(values);
            var pick = new ComboBox { Width = 130, ItemsSource = choices, PlaceholderText = "选择已有", IsEnabled = choices.Length > 0 };
            AutomationProperties.SetName(pick, "选择已有" + label);
            AutomationProperties.SetName(editor, label);
            pick.SelectionChanged += (_, _) =>
            {
                if (pick.SelectedItem is not string value) return;
                editor.Text = value;
                onPick?.Invoke(value);
                pick.SelectedIndex = -1;
            };
            fields.Children.Add(Ui.Label(label, 13));
            fields.Children.Add(Ui.Layout("Auto", "*,10,Auto", (editor, 0, 0), (pick, 0, 2)));
        }
        AddField("造型名", name, entry.Images.Select(i => i.LookName), value =>
        {
            var shared = ImagesGallery.SharedTraits(entry.Images, value);
            hair.Text = shared.Hair; outfit.Text = shared.Outfit;
        });
        AddField("发型", hair, entry.Images.Select(i => i.Hairstyle));
        AddField("衣着", outfit, entry.Images.Select(i => i.Outfit));
        fields.Children.Add(new TextBlock
        {
            Text = "选用已有造型会带入共同的发型和衣着。三项均可留空。" +
                (_project.FormatVersion < 3 ? "首次保存造型后，请用墨舟 0.7.0 或更新版本打开本书。" : ""),
            FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap
        });
        var cancel = Ui.Button("取消", () => dialog.Close(false)); cancel.IsCancel = true;
        var save = Ui.Primary(Ui.Button("保存造型", () => dialog.Close(true))); save.IsDefault = true;
        var actions = Ui.Row(cancel, save); actions.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = Ui.Layout("*,12,Auto", "*", (new ScrollViewer { Content = fields }, 0, 0), (actions, 2, 0));
        dialog.Opened += (_, _) => name.Focus();
        if (!await dialog.ShowDialog<bool>(this) || _entry != entry || !entry.Images.Contains(image)) return;
        var look = (name.Text?.Trim() ?? "", hair.Text?.Trim() ?? "", outfit.Text?.Trim() ?? "");
        if ((image.LookName, image.Hairstyle, image.Outfit) == look) return;
        (image.LookName, image.Hairstyle, image.Outfit) = look;
        await SaveGallery(entry);
    }

    private async Task ShowImage(EntryImage image)
    {
        if (!InBook || _entry == null || !_entry.Images.Contains(image) || _transition) return;
        var store=_store;
        var entry=_entry;
        var bitmap=await ImageJob("载入参考图",1,(token,_)=>ImagesCodec.PreviewAsync(store.Images,image,token));
        if(bitmap==null) return;
        if(_entry!=entry || _store!=store || !entry.Images.Contains(image)) { bitmap.Dispose(); return; }
        var window = Ui.Dialog(string.IsNullOrWhiteSpace(image.Title) ? "参考图" : image.Title, 930, 700);
        window.MinWidth = 520; window.MinHeight = 340;
        var picture = new Image
        {
            Source = bitmap, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var scroll = new ScrollViewer
        {
            Content = picture, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        var zoom = new Slider { Minimum = 5, Maximum = 400, Value = 100, Width = 160 };
        AutomationProperties.SetName(zoom, "图片缩放百分比");
        var percent = Ui.Label("100%", 12); percent.MinWidth = 48;
        bool fitting = true, updating = false;
        void Apply()
        {
            picture.Width = bitmap.PixelSize.Width * zoom.Value / 100;
            picture.Height = bitmap.PixelSize.Height * zoom.Value / 100;
            percent.Text = $"{zoom.Value:0}%";
        }
        void Fit()
        {
            if (picture.Source == null) return;
            fitting = updating = true;
            zoom.Value = Math.Clamp(100 * Math.Min((scroll.Bounds.Width - 16) / bitmap.PixelSize.Width,
                (scroll.Bounds.Height - 16) / bitmap.PixelSize.Height), 5, 100);
            updating = false;
            Apply();
        }
        zoom.ValueChanged += (_, _) => { if (!updating) fitting = false; Apply(); };
        scroll.SizeChanged += (_, _) => { if (fitting) Fit(); };
        var close = Ui.Button("关闭", window.Close);
        var tools = Ui.Row(Ui.Button("适应窗口", Fit), zoom, percent, close);
        tools.HorizontalAlignment = HorizontalAlignment.Center;
        window.Content = Ui.Layout("*,12,Auto", "*", (scroll, 0, 0), (tools, 2, 0));
        window.Opened += (_, _) => Fit();
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.Closed += (_, _) =>
        {
            picture.Source = null;
            bitmap.Dispose();
            if (_imagePreview == window) { _imagePreview = null; _previewOwner = null; }
        };
        _imagePreview?.Close();
        try { window.Show(this); }
        catch { bitmap.Dispose(); throw; }
        _imagePreview = window;
        _previewOwner = _entry;
    }
}
