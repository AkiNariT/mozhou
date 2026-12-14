using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Mozhou.Desktop;

// Each shared brush keeps its identity, including brushes already assigned to chat messages
// and graph cards. Switching themes never requires rebuilding the editor or losing its undo stack.
public sealed class EditorPalette : INotifyPropertyChanged
{
    private bool _dark;
    public bool Dark
    {
        get => _dark;
        set
        {
            if (_dark == value) return;
            _dark = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public Color Ink       => Pick(0x2C2824, 0xF1E9DB);
    public Color Muted     => Pick(0x716A61, 0xC1B7A9);
    public Color Accent    => Pick(0x9A4A3B, 0xF0A78F);
    public Color Line      => Pick(0xDCD5C8, 0x55504B);
    public Color Paper     => Pick(0xFFFCF6, 0x252422);
    public Color Surface   => Pick(0xF3EFE6, 0x1C1B1A);
    public Color Subtle    => Pick(0xEAE4D9, 0x36332F);
    public Color Selection => Pick(0xEDE2D6, 0x493832);
    public Color Hover     => Pick(0xEEE8DD, 0x34312E);
    public Color Highlight => Pick(0xD8C6AD, 0xAE886A);
    public Color ErrorInk  => Pick(0xB24832, 0xFF9986);
    public Color SavedInk  => Pick(0x536C58, 0xA6CFB4);
    public Color NoticeInk => Pick(0x806241, 0xE6BF8A);

    private Color Pick(int light, int dark)
    {
        int rgb = Dark ? dark : light;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}

internal sealed record EditorFontOption(string Source, string Label);

internal sealed record EditorAppearance(bool Dark, string Font, int Size, double Spacing)
{
    internal static readonly EditorAppearance Default = new(false, "", 18, 1.7);
    private static readonly Lazy<IReadOnlyList<EditorFontOption>> Installed = new(LoadFonts);
    internal static IReadOnlyList<EditorFontOption> Fonts => Installed.Value;

    private static IReadOnlyList<EditorFontOption> LoadFonts()
    {
        string[] preferred = ["SimSun", "Microsoft YaHei", "Microsoft YaHei UI", "KaiTi", "FangSong", "DengXian", "SimHei", "NSimSun"];
        var chinese = XmlLanguage.GetLanguage("zh-CN");
        var choices = System.Windows.Media.Fonts.SystemFontFamilies
            .Where(font => !string.IsNullOrWhiteSpace(font.Source) && !font.Source.StartsWith('@'))
            .Select(font => new EditorFontOption(font.Source, font.FamilyNames.TryGetValue(chinese, out var zh) ? zh : font.Source))
            .DistinctBy(font => font.Source, StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => Array.IndexOf(preferred, font.Source) is var index && index >= 0 ? index : preferred.Length)
            .ThenBy(font => font.Label, StringComparer.CurrentCultureIgnoreCase);
        return [new EditorFontOption("", "默认书稿字体"), .. choices];
    }

    internal static EditorAppearance From(UserSettings settings)
    {
        var name = settings.EditorFont;
        var font = !string.IsNullOrWhiteSpace(name) && Fonts.Any(f => f.Source == name) ? name : "";
        var size = settings.EditorFontSize is >= 12 and <= 36 ? settings.EditorFontSize : Default.Size;
        var spacing = settings.EditorLineSpacing is >= 1.4 and <= 2.6 ? Math.Round(settings.EditorLineSpacing, 1) : Default.Spacing;
        return new(settings.DarkMode, font, size, spacing);
    }

    internal void StoreIn(UserSettings settings)
    {
        settings.DarkMode = Dark;
        settings.EditorFont = Font;
        settings.EditorFontSize = Size;
        settings.EditorLineSpacing = Spacing;
    }

    internal void ApplyTo(TextBox editor)
    {
        editor.FontFamily = Font.Length == 0 ? (FontFamily)editor.FindResource("DisplayFont")
            : new FontFamily(Font + ", SimSun, Microsoft YaHei UI");
        editor.FontSize = Size;
        TextBlock.SetLineStackingStrategy(editor, LineStackingStrategy.BlockLineHeight);
        TextBlock.SetLineHeight(editor, Math.Round(Size * Spacing));
    }
}
