using System.Windows;
using System.Windows.Controls;

namespace Mozhou.Desktop;

internal partial class AppearanceWindow : Window
{
    private readonly Action<EditorAppearance> _preview;
    private bool _ready;
    internal EditorAppearance Choice { get; private set; } = EditorAppearance.Default;

    internal AppearanceWindow(EditorAppearance current, Action<EditorAppearance> preview)
    {
        InitializeComponent();
        _preview = preview;
        FontChoice.ItemsSource = EditorAppearance.Fonts;
        SizeChoice.ItemsSource = Enumerable.Range(12, 25).ToArray();
        SpacingChoice.ItemsSource = Enumerable.Range(14, 13).Select(x => x / 10d).ToArray();
        Select(current);
    }

    private void Select(EditorAppearance appearance)
    {
        _ready = false;
        ThemeChoice.SelectedIndex = appearance.Dark ? 1 : 0;
        FontChoice.SelectedValue = appearance.Font;
        SizeChoice.SelectedItem = appearance.Size;
        SpacingChoice.SelectedItem = appearance.Spacing;
        _ready = true;
        RefreshSample();
    }

    private void RefreshSample()
    {
        if (!_ready || FontChoice.SelectedItem is not EditorFontOption font ||
            SizeChoice.SelectedItem is not int size || SpacingChoice.SelectedItem is not double spacing) return;
        Choice = new EditorAppearance(ThemeChoice.SelectedIndex == 1, font.Source, size, spacing);
        Choice.ApplyTo(Sample);
        _preview(Choice);
    }

    private void ChoiceChanged(object sender, SelectionChangedEventArgs e) => RefreshSample();
    private void ResetClick(object sender, RoutedEventArgs e) => Select(EditorAppearance.Default);
    private void SaveClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
