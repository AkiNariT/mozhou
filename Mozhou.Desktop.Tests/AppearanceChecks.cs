using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Mozhou.Core;
using Mozhou.Desktop;

internal static class AppearanceChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "appearance-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        var priorPath = SettingsStore.DataRoot;
        var directory = typeof(SettingsStore).GetProperty(nameof(SettingsStore.DataRoot))!;
        directory.SetValue(null, root);
        var palette = (EditorPalette)Application.Current.FindResource("Palette");
        var wasDark = palette.Dark;
        var shutdown = Application.Current.ShutdownMode;
        // The next suite uses a dispatcher frame. Closing these temporary windows must
        // not schedule application shutdown before that frame has had a chance to run.
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            File.WriteAllText(Path.Combine(root, "mozhou-settings.json"), """{"Model":"untouched"}""");
            var window = new MainWindow(null);
            var editor = (TextBox)window.FindName("ContentBox");
            var shelf = (BookshelfView)window.FindName("ShelfPane");
            var paper = (SolidColorBrush)window.FindResource("Paper");
            var ink = (SolidColorBrush)window.FindResource("Ink");
            var oldPaper = paper.Color;
            check(!palette.Dark && editor.FontSize == 18 && TextBlock.GetLineHeight(editor) == 31,
                "legacy settings retain the original paper, font size and line height");
            check(shelf.FindName("AppearanceButton") is Button, "appearance is available without opening a book");
            var fonts = EditorAppearance.Fonts;
            var font = fonts.First(f => f.Source.Length != 0);
            var style = new EditorAppearance(true, font.Source, 24, 2);
            var graph = (GraphView)window.FindName("CharacterGraph");
            graph.Render(new NovelProject { Entries = [new NovelEntry { Kind = "character", Title = "林知夏" }] });
            var canvas = (Canvas)((ScrollViewer)graph.Content).Content;
            var card = canvas.Children.OfType<Border>().Single();
            editor.Text = "春江潮水\r\n海上明月";
            editor.Select(1, 2);
            window.EditAppearance((current, preview) =>
            {
                preview(style);
                check(palette.Dark && paper.Color.R < 80 && ink.Color.R > 200 &&
                    ((SolidColorBrush)shelf.Background).Color.R < 80 && ((SolidColorBrush)card.Background).Color == paper.Color,
                    "dark preview updates previously created shelf and graph card brushes");
                check(editor.FontFamily.Source.StartsWith(font.Source, StringComparison.Ordinal) &&
                    editor.FontSize == 24 && TextBlock.GetLineHeight(editor) == 48,
                    "live preview applies installed font, size and spacing to the manuscript");
                return null;
            });
            check(!palette.Dark && paper.Color == oldPaper && !SettingsStore.Read().DarkMode && editor.FontSize == 18,
                "canceling appearance reverts the palette and typography without persisting the preview");
            check(editor.Text == "春江潮水\r\n海上明月" && editor.SelectionStart == 1 && editor.SelectionLength == 2,
                "typography preview leaves manuscript and selection untouched");
            window.EditAppearance((_, _) => style);
            var reopened = new MainWindow(null);
            var after = (TextBox)reopened.FindName("ContentBox");
            check(EditorAppearance.From(SettingsStore.Read()) == style && SettingsStore.Read().Model == "untouched" &&
                after.FontSize == 24 && TextBlock.GetLineHeight(after) == 48 && palette.Dark,
                "restarting uses persisted layout and keeps the existing AI preferences");
            var sample = new TextBox { Style = (Style)window.FindResource(typeof(TextBox)), Text = "春江潮水\r\n海上明月", AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Top };
            var panel = new StackPanel { Children = { sample } };
            style.ApplyTo(sample);
            panel.Measure(new Size(520, 420)); panel.Arrange(new Rect(0, 0, 520, 420)); panel.UpdateLayout();
            var actual = sample.GetRectFromCharacterIndex(6).Y - sample.GetRectFromCharacterIndex(0).Y;
            check(Math.Abs(actual - 48) <= 1, "the WPF text editor renders the chosen distance between consecutive lines");
            var fallback = EditorAppearance.From(new UserSettings { EditorFont = "unknown-font-not-on-this-system", EditorFontSize = 0, EditorLineSpacing = double.NaN });
            check(fallback == EditorAppearance.Default, "invalid or unavailable typography falls back to safe defaults");
            EditorAppearance? lastPreview = null;
            var dialog = new AppearanceWindow(style, preview => lastPreview = preview);
            dialog.Measure(new Size(540, 520)); dialog.Arrange(new Rect(0, 0, 540, 520));
            check(dialog.Choice == style && ((ComboBox)dialog.FindName("FontChoice")).SelectedItem != null,
                "appearance dialog loads the active font and valid settings");
            ((ComboBox)dialog.FindName("SizeChoice")).SelectedItem = 20;
            ((ComboBox)dialog.FindName("SpacingChoice")).SelectedItem = 1.5;
            ((ComboBox)dialog.FindName("ThemeChoice")).SelectedIndex = 0;
            check(lastPreview == new EditorAppearance(false, font.Source, 20, 1.5) &&
                TextBlock.GetLineHeight((TextBox)dialog.FindName("Sample")) == 30,
                "changing the controls immediately updates the appearance sample");
            ((Button)dialog.FindName("ResetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(lastPreview == EditorAppearance.Default && dialog.Choice == EditorAppearance.Default,
                "the reset button restores the default typography and theme");
            dialog.Close(); reopened.Close(); window.Close();
        }
        finally
        {
            palette.Dark = wasDark;
            Application.Current.ShutdownMode = shutdown;
            directory.SetValue(null, priorPath);
        }
    }
}
