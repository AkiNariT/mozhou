using System.Windows;
using Microsoft.Win32;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class ProofRulesWindow : Window
{
    private readonly TextToolFiles _file;
    internal ProofRulesWindow(TextToolFiles file)
    {
        InitializeComponent();
        _file = file;
        Editor.Text = file.Text;
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "追加 UTF-8 文本词表", Filter = "文本文件|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var extra = TextToolFiles.ReadText(dialog.FileName);
            TextTools.ParseRules(Editor.Text + "\n" + extra);
            Editor.AppendText(Environment.NewLine + extra);
            Editor.ScrollToEnd();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导入失败"); }
    }

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "用内置词表替换当前列表？保存后才会生效。", "还原内置词表",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            Editor.Text = TextTools.DefaultRules;
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            TextTools.ParseRules(Editor.Text);
            _file.Save(Editor.Text);
            DialogResult = true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "词表未保存"); }
    }
}
