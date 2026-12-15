using System.Windows;
using System.Windows.Controls;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class MainWindow
{
    private bool _referenceOpen;
    private bool _bindingSources;

    private void ToggleReference(object sender, RoutedEventArgs e)
    {
        if (_store == null) return;
        if (_focus) FocusClick(this,e);
        _referenceOpen = !_referenceOpen;
        UpdateSidePanel();
    }

    private void UpdateSidePanel()
    {
        ChapterHost.Visibility = _focus ? Visibility.Collapsed : Visibility.Visible;
        AssistantPane.Visibility = !_focus && !_referenceOpen ? Visibility.Visible : Visibility.Collapsed;
        ReferencePane.Visibility = !_focus && _referenceOpen ? Visibility.Visible : Visibility.Collapsed;
        ReferenceToggle.Content = _referenceOpen ? "收起资料" : "资料对照";
        RefreshReferencePane();
    }

    private void RefreshReferencePane()
    {
        if (!_referenceOpen || _store == null || _bindingSources) return;
        var id = (ReferenceSource.SelectedItem as DeskReference)?.Id;
        var sources = DeskReference.List(_project, ReferenceSearch.Text);
        _bindingSources = true;
        try
        {
            ReferenceSource.ItemsSource = sources;
            ReferenceSource.SelectedItem = sources.Find(item => item.Id == id) ?? sources.FirstOrDefault();
        }
        finally { _bindingSources = false; }
        UpdateReferenceText();
    }

    private void FilterReference(object sender,TextChangedEventArgs e) => RefreshReferencePane();
    private void PickReference(object sender, SelectionChangedEventArgs e) => UpdateReferenceText();
    private void UpdateReferenceText()
    {
        if (_bindingSources || ReferenceText == null) return;
        var source = ReferenceSource.SelectedItem as DeskReference;
        if (source == null) ReferenceText.Text = _referenceOpen ? "没有匹配的资料。" : "";
        else ReferenceText.Text = source.Id == _selected?.Id ? ContentBox.Text : source.Text;
    }

    private void ShowAssistantPanel()
    {
        if (_focus) FocusClick(this,new RoutedEventArgs());
        _referenceOpen = false;
        UpdateSidePanel();
    }

    private void ClearReferencePane()
    {
        _referenceOpen = false;
        ReferenceSource.ItemsSource = null;
        ReferenceSearch.Clear();
        ReferenceText.Clear();
        UpdateSidePanel();
    }
}
