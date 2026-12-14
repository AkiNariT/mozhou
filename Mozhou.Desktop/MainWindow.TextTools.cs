using System.Windows;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private void ProofreadClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        try
        {
            var window = new ProofreadWindow(_project.CreateSaveSnapshot(),
                _selected?.Kind == "chapter" ? _selected.Id : null, TextToolFiles.Rules(SettingsStore.DataRoot),
                (hit, text, index) => ReplaceMatches([hit], text, index) ? _project.CreateSaveSnapshot() : null)
                { Owner = this, Icon = Icon };
            if (window.ShowDialog() == true && window.Destination is { } hit) RevealHit(hit, window.Index);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "敏感词与错别字检查"); }
    }

    private void CharacterStatsClick(object sender, RoutedEventArgs e)
    {
        if (_store == null || !CanSwitchProjects() || !Flush()) return;
        try
        {
            var window = new CharacterStatsWindow(_project.CreateSaveSnapshot(),
                TextToolFiles.Aliases(SettingsStore.DataRoot, _project.Id)) { Owner = this, Icon = Icon };
            if (window.ShowDialog() != true) return;
            if (window.Destination is { } hit) RevealHit(hit, 0);
            else if (window.CharacterId is { } id) NavigateToEntry(id);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "人物出场统计"); }
    }
}
