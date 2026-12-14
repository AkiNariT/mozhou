using Mozhou.Core;
using Mozhou.Desktop;

internal static class ExchangeDesktopChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var manuscript = new NovelProject { Title = "来信", Entries = [
            new NovelEntry { Group = "上册", Title = "甲", Content = "一" },
            new NovelEntry { Title = "乙", Content = "二" }
        ] };
        var dialog = new ExchangePreviewWindow(manuscript);
        check(dialog.Chapters.Items.Count == 2 && dialog.Sample.Text == "一", "导入预览列出章节与首章正文");
        dialog.Chapters.SelectedIndex = 1;
        check(dialog.Sample.Text == "二" && dialog.Sample.IsReadOnly, "切换导入预览章节");
        dialog.BookTitle.Text = "  ";
        check(!dialog.Confirm.IsEnabled, "禁止空白书名");
        dialog.BookTitle.Text = "新来信";
        check(dialog.Confirm.IsEnabled && manuscript.Title == "来信", "取消前不改写待导入内容");
        dialog.Close();
    }
}
