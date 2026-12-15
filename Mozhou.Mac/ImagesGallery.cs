using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class ImagesGallery : UserControl
{
    private const int Stride = 176;
    private readonly ComboBox _look = new(), _hair = new(), _outfit = new();
    private readonly Button _toggle, _add;
    private readonly ScrollViewer _strip;
    private readonly Canvas _cards = new();
    private readonly Grid _filters;
    private readonly StackPanel _details;
    private readonly TextBlock _empty = Ui.Label("没有符合这些条件的参考图。");
    private readonly Dictionary<int, (Control Card, Image Pixels)> _visible = [];
    private ProjectImageStore? _storage;
    private NovelEntry? _entry;
    private EntryImage[] _items = [];
    private bool _expanded, _settingFilters, _queued;
    private CancellationTokenSource? _loadScope;
    private bool Character => _entry?.Kind == "character";
    private static readonly SemaphoreSlim Decoder = new(1, 1);

    internal event Action? Add;
    internal event Action<EntryImage>? Preview, EditLook, Remove;

    internal ImagesGallery()
    {
        _toggle = Ui.Button("", () => { _expanded = !_expanded; UpdateDisplay(); });
        _add = Ui.Button("＋ 添加图片", () => Add?.Invoke());
        _toggle.Background = Brushes.Transparent;
        _add.HorizontalAlignment = HorizontalAlignment.Right;
        _add.Background = Brushes.Transparent;
        _strip = new ScrollViewer
        {
            Content = _cards, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _filters = Ui.Layout("Auto", "*,8,*,8,*", (_look, 0, 0), (_hair, 0, 2), (_outfit, 0, 4));
        foreach (var (filter, name) in new[] { (_look, "造型"), (_hair, "发型"), (_outfit, "衣着") })
        {
            filter.HorizontalAlignment = HorizontalAlignment.Stretch;
            filter.MinWidth = 0;
            AutomationProperties.SetName(filter, "按" + name + "筛选");
            filter.SelectionChanged += (_, _) => { if (!_settingFilters) ApplyFilters(); };
        }
        _details = Ui.Column(_filters, _empty, _strip);
        _details.Spacing = 5;
        var root = Ui.Column(Ui.Layout("Auto", "*,Auto", (_toggle, 0, 0), (_add, 0, 1)), _details);
        root.Spacing = 3;
        Content = root;
        _strip.ScrollChanged += (_, _) => QueueVisible();
        _strip.SizeChanged += (_, _) => QueueVisible();
        AttachedToVisualTree += (_, _) => QueueVisible();
        DetachedFromVisualTree += (_, _) => Release();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (IsVisible) QueueVisible(); else Release();
        };
        SetEntry(null, null);
    }

    internal void SetEntry(ProjectImageStore? storage, NovelEntry? entry)
    {
        bool same = ReferenceEquals(_entry, entry) && ReferenceEquals(storage, _storage);
        bool previouslyEmpty = !_toggle.IsEnabled;
        _storage = storage; _entry = entry;
        IsVisible = entry != null && storage != null;
        List<EntryImage> images = entry?.Images ?? [];
        _add.IsEnabled = IsVisible;
        _toggle.IsEnabled = images.Count != 0;
        if (images.Count == 0) _expanded = false;
        else if (!same || previouslyEmpty) _expanded = true;
        _filters.IsVisible = Character;
        _cards.Height = Character ? 152 : 132;
        _strip.Height = _cards.Height + 8;
        _settingFilters = true;
        try
        {
            SetOptions(_look, images.Select(i => i.LookName), same, "全部造型", "未命名");
            SetOptions(_hair, images.Select(i => i.Hairstyle), same, "全部发型", "未填写发型");
            SetOptions(_outfit, images.Select(i => i.Outfit), same, "全部衣着", "未填写衣着");
        }
        finally { _settingFilters = false; }
        ApplyFilters();
    }

    private sealed record Option(string? Value, string Caption)
    {
        public override string ToString() => Caption;
    }

    private void SetOptions(ComboBox box, IEnumerable<string> values, bool same, string all, string empty)
    {
        string? previous = same ? Selected(box) : null;
        if (!Character) { box.ItemsSource = null; return; }
        var options = new List<Option> { new(null, all), new("", empty) };
        foreach (var value in DistinctValues(values))
            options.Add(new(value, value == all || value == empty || value.StartsWith('「') ? $"「{value}」" : value));
        box.ItemsSource = options;
        box.SelectedItem = options.FirstOrDefault(o => string.Equals(o.Value, previous, StringComparison.OrdinalIgnoreCase)) ?? options[0];
    }

    internal static string[] DistinctValues(IEnumerable<string> values) =>
        values.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.CurrentCulture).ToArray();

    private static string? Selected(ComboBox box) => (box.SelectedItem as Option)?.Value;
    private static bool Matches(string raw, string? filter) =>
        filter == null || string.Equals(raw.Trim(), filter, StringComparison.OrdinalIgnoreCase);

    internal static (string Hair, string Outfit) SharedTraits(IEnumerable<EntryImage> images, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return ("", "");
        var group = images.Where(i => Matches(i.LookName, name.Trim())).ToArray();
        static string Common(IEnumerable<string> values)
        {
            var distinct = values.Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            return distinct.Length == 1 ? distinct[0] : "";
        }
        return (Common(group.Select(i => i.Hairstyle)), Common(group.Select(i => i.Outfit)));
    }

    internal (string Look, string Hair, string Outfit) ImportLook()
    {
        if (!Character || _entry == null) return ("", "", "");
        string name = Selected(_look) ?? "";
        var common = SharedTraits(_entry.Images, name);
        return (name, Selected(_hair) ?? common.Hair, Selected(_outfit) ?? common.Outfit);
    }

    private void ApplyFilters()
    {
        Release();
        _items = _entry?.Images.Where(i => !Character || Matches(i.LookName, Selected(_look))
            && Matches(i.Hairstyle, Selected(_hair)) && Matches(i.Outfit, Selected(_outfit))).ToArray() ?? [];
        _cards.Width = (double)Stride * _items.Length;
        _strip.Offset = default;
        UpdateDisplay();
    }

    private void UpdateDisplay()
    {
        int total = _entry?.Images.Count ?? 0;
        var count = total == _items.Length ? total.ToString() : $"{_items.Length} / {total}";
        _toggle.Content = (_expanded ? "▾ " : "▸ ") + "参考图 · " + count;
        _details.IsVisible = _expanded;
        _strip.IsVisible = _items.Length > 0;
        _empty.IsVisible = !_strip.IsVisible;
        if (_expanded) QueueVisible(); else Release();
    }

    private void Release()
    {
        _loadScope?.Cancel();
        _loadScope?.Dispose();
        _loadScope = null;
        foreach (var index in _visible.Keys.ToArray()) ReleaseCard(index);
    }

    private void ReleaseCard(int index)
    {
        if (!_visible.Remove(index, out var slot)) return;
        _cards.Children.Remove(slot.Card);
        var bitmap = slot.Pixels.Source as Bitmap;
        slot.Pixels.Source = null;
        bitmap?.Dispose();
    }

    private void QueueVisible()
    {
        if (_queued || !_expanded) return;
        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            if (!_expanded || _storage == null || _strip.Viewport.Width <= 0 || !IsLoaded || !IsVisible) return;
            var (start, end) = VisibleRange(_strip.Offset.X, _strip.Viewport.Width, _items.Length);
            foreach (var index in _visible.Keys.ToArray())
                if (index < start || index >= end) ReleaseCard(index);
            for (int i = start; i < end; i++)
                if (!_visible.ContainsKey(i)) AddCard(i, _items[i], _storage);
        }, DispatcherPriority.Loaded);
    }

    internal static (int Start, int End) VisibleRange(double offset, double width, int count)
    {
        int start = Math.Clamp((int)Math.Floor(offset / Stride) - 1, 0, count);
        int end = Math.Clamp((int)Math.Ceiling((offset + width) / Stride) + 1, start, count);
        return (start, end);
    }

    private void AddCard(int index, EntryImage image, ProjectImageStore store)
    {
        var title = string.IsNullOrWhiteSpace(image.Title) ? "参考图片" : image.Title;
        var pixels = new Image { Stretch = Stretch.Uniform, Width = 156, Height = 72 };
        var preview = Ui.Button("载入中…", () => Preview?.Invoke(image));
        preview.IsEnabled = false;
        preview.Padding = new Thickness(3); preview.Width = 164; preview.Height = 80;
        preview.HorizontalContentAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetName(preview, "放大查看 " + title);
        ToolTip.SetTip(preview, title);
        var remove = Ui.Button("移除", () => Remove?.Invoke(image));
        var actions = Ui.Row();
        var body = Ui.Column(preview, Ui.Label(title, 12));
        body.Spacing = 2;
        body.Width = Stride - 10;
        if (Character)
        {
            string summary = string.IsNullOrWhiteSpace(image.LookName)
                ? string.Join(" · ", new[] { image.Hairstyle, image.Outfit }.Where(x => !string.IsNullOrWhiteSpace(x)))
                : image.LookName;
            var look = Ui.Label(summary.Length == 0 ? "未分类" : summary, 12);
            ToolTip.SetTip(look, $"造型　{image.LookName}\n发型　{image.Hairstyle}\n衣着　{image.Outfit}");
            body.Children.Add(look);
            actions.Children.Add(Ui.Button(string.IsNullOrWhiteSpace(image.LookName) ? "造型起名" : "编辑造型", () => EditLook?.Invoke(image)));
        }
        actions.Children.Add(remove);
        foreach (var button in actions.Children.OfType<Button>())
        {
            button.FontSize = 12; button.Padding = new Thickness(8, 3); button.MinHeight = 24;
        }
        body.Children.Add(actions);
        Canvas.SetLeft(body, index * (double)Stride);
        _cards.Children.Add(body);
        _visible[index] = (body, pixels);
        _ = LoadPixels((_loadScope ??= new CancellationTokenSource()).Token);

        async Task LoadPixels(CancellationToken cancellation)
        {
            bool Current() => _visible.TryGetValue(index, out var item) && item.Card == body;
            try { await Decoder.WaitAsync(cancellation); }
            catch (OperationCanceledException) { return; }
            try
            {
                if (!Current()) return;
                var bitmap = await Task.Run(() => ImagesCodec.Load(store.ResolvePath(image)));
                if (!Current()) { bitmap.Dispose(); return; }
                pixels.Source = bitmap;
                preview.Content = pixels;
                preview.IsEnabled = true;
            }
            catch (Exception error)
            {
                if (!Current()) return;
                preview.Content = error is FileNotFoundException or DirectoryNotFoundException ? "图片文件缺失" : "图片无法读取";
                ToolTip.SetTip(preview, error.Message);
            }
            finally { Decoder.Release(); }
        }
    }
}
