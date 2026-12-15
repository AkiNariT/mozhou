using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Mozhou.Core;

namespace Mozhou.Desktop;

public partial class WritingGoalsWindow : Window
{
    private readonly WritingTotals totals;
    private readonly int words;
    private readonly DateOnly today;
    private DateOnly month;
    public int Daily { get; private set; }
    public int Book { get; private set; }

    public WritingGoalsWindow(WritingTotals totals, int words, DateOnly today)
    {
        this.totals = totals; this.words = words; this.today = today; month = new(today.Year, today.Month, 1);
        InitializeComponent();
        TodayLabel.Text = today.ToString("yyyy 年 M 月 d 日",CultureInfo.InvariantCulture);
        TodayCount.Text = $"{totals.Net(today):N0} 字";
        BookCount.Text = $"{words:N0} 字";
        DailyBox.Text = totals.DailyGoal.ToString(CultureInfo.InvariantCulture);
        BookBox.Text = totals.BookGoal.ToString(CultureInfo.InvariantCulture);
        RenderMonth();
    }

    private void Recalculate(object sender, TextChangedEventArgs e)
    {
        if (ConfirmButton == null) return;
        static bool Parse(TextBox box, out int n) =>
            int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n <= 1_000_000_000;
        if (!Parse(DailyBox, out var daily) || !Parse(BookBox, out var book))
        {
            InputError.Text = "请输入 0 到 10 亿的整数字数。"; ConfirmButton.IsEnabled = false; return;
        }
        ConfirmButton.IsEnabled = true; InputError.Text = "";
        Daily = daily; Book = book;
        static void Describe(long count, int target, ProgressBar bar, TextBlock hint)
        {
            var percent = target == 0 ? 0 : Math.Clamp(count * 100.0 / target, 0, 100);
            bar.Value = percent;
            hint.Text = target == 0 ? "未设置目标" : count >= target ? "已达成 · 100%" :
                $"{Math.Floor(percent)}%  ·  还需 {target - count:N0} 字";
        }
        Describe(totals.Net(today), Daily, TodayBar, TodayHint);
        Describe(words, Book, BookBar, BookHint);
    }

    private void Earlier(object sender, RoutedEventArgs e)
    {
        if (month.Year == 1 && month.Month == 1) return;
        month = month.AddMonths(-1); RenderMonth();
    }
    private void Later(object sender, RoutedEventArgs e)
    {
        if (month.AddMonths(1) <= today) { month = month.AddMonths(1); RenderMonth(); }
    }
    private void RenderMonth()
    {
        MonthLabel.Text = month.ToString("yyyy 年 M 月", CultureInfo.InvariantCulture);
        var days = Enumerable.Range(0,DateTime.DaysInMonth(month.Year, month.Month)).Select(month.AddDays)
            .TakeWhile(d => d <= today).Reverse().ToList();
        NextButton.IsEnabled = month.AddMonths(1) <= today;
        MonthCount.Text = $"净增 {days.Sum(totals.Net):N0} 字  ·  正增长 {days.Count(d => totals.Net(d)>0)} 天";
        double scale = Math.Max(1, days.Max(d => Math.Abs((double)totals.Net(d))));
        DailyRows.Children.Clear();
        CalendarDays.Children.Clear();
        foreach(var header in "一二三四五六日")
            CalendarDays.Children.Add(new TextBlock {Text=header.ToString(), HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(2)});
        var calendar=WritingAids.Calendar(totals,month,today);
        for(int i=0;i<calendar[0].Column;i++) CalendarDays.Children.Add(new Border());
        foreach(var day in calendar)
        {
            var label=new TextBlock {Text=day.Caption,FontSize=12, TextTrimming=TextTrimming.CharacterEllipsis,
                FontWeight=day.Date==today?FontWeights.Bold:FontWeights.Normal,TextAlignment=TextAlignment.Center};
            CalendarDays.Children.Add(new Border { ToolTip=day.Detail,Margin=new Thickness(2),Padding=new Thickness(2,6,2,6),
                CornerRadius=new CornerRadius(4),Child=label,Opacity=day.Future ? .42 : 1,
                Background=(Brush)new BrushConverter().ConvertFromString(day.Color)! });
        }
        foreach (var date in days)
        {
            var net = totals.Net(date);
            var row = new DockPanel { Margin = new Thickness(0,6,8,6) };
            row.Children.Add(new TextBlock { Width = 100, Text = date == today ? "今天" : date.ToString("MM 月 dd 日",CultureInfo.InvariantCulture) });
            var label = new TextBlock { Width = 116, TextAlignment = TextAlignment.Right, Text = net.ToString("+#,0;-#,0;0",CultureInfo.CurrentCulture) + " 字" };
            DockPanel.SetDock(label, Dock.Right); row.Children.Add(label);
            row.Children.Add(new ProgressBar { Style = (Style)FindResource("Bar"), Value = Math.Abs((double)net) * 100 / scale,
                Foreground = (Brush)FindResource(net < 0 ? "Muted" : "Accent") });
            DailyRows.Children.Add(row);
        }
    }
    private void SaveClick(object sender, RoutedEventArgs e) { if (ConfirmButton.IsEnabled) DialogResult = true; }
}
