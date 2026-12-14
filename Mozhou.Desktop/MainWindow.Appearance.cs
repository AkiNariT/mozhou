using System.Windows;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private void ApplyAppearance() => PreviewAppearance(EditorAppearance.From(_settings));

    private void PreviewAppearance(EditorAppearance appearance)
    {
        ((EditorPalette)FindResource("Palette")).Dark = appearance.Dark;
        appearance.ApplyTo(ContentBox);
    }

    private void AppearanceClick(object sender, RoutedEventArgs e) => ShowAppearanceDialog();

    internal void ShowAppearanceDialog()
    {
        try
        {
            EditAppearance((current, preview) =>
            {
                var dialog = new AppearanceWindow(current, preview) { Owner = this, Icon = Icon };
                return dialog.ShowDialog() == true ? dialog.Choice : null;
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "未能应用外观设置，已恢复原来的排版。\n" + ex.Message,
                "外观与排版", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void EditAppearance(Func<EditorAppearance, Action<EditorAppearance>, EditorAppearance?> choose)
    {
        var previous = EditorAppearance.From(_settings);
        var saved = false;
        try
        {
            if (choose(previous, PreviewAppearance) is not { } next) return;
            PreviewAppearance(next);
            next.StoreIn(_settings);
            SettingsStore.Write(_settings);
            saved = true;
        }
        finally
        {
            if (!saved)
            {
                previous.StoreIn(_settings);
                PreviewAppearance(previous);
            }
        }
    }
}
