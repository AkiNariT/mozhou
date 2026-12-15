using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed class GoalsTool : ToolWindow
{
    private readonly DateOnly today;
    private DateOnly month;
    private readonly WritingTotals totals;
    private readonly int words;
    private readonly TextBox daily, book;
    private readonly Button save, next, previous;
    private readonly ProgressBar dailyBar = new(), bookBar = new();
    private readonly TextBlock dailyHint = Label(), bookHint = Label(), monthTitle = Label("", 17), monthNet = Label();
    private readonly StackPanel days = new() { Spacing = 9 };
    public int DailyGoal { get; private set; }
    public int BookGoal { get; private set; }

    public GoalsTool(WritingTotals totals, int words, DateOnly today) : base("写作目标与统计", 790, 605)
    {
        this.totals = totals;
        this.words = words;
        this.today = today;
        month = new DateOnly(today.Year, today.Month, 1);
        daily = Input("每日目标", totals.DailyGoal.ToString(CultureInfo.InvariantCulture));
        book = Input("全书目标", totals.BookGoal.ToString(CultureInfo.InvariantCulture));
        save = Act("保存目标", () => Finish(), true);
        previous = Act("上个月", () => { month = month.AddMonths(-1); RenderMonth(); });
        next = Act("下个月", () => { month = month.AddMonths(1); RenderMonth(); });
        var goals = Columns("*,*",
            Rows("Auto,Auto,Auto,Auto", Label($"今日净增　{totals.Net(today):N0} 字", 18),
                Columns("Auto,*", Label("每日目标"), daily), dailyBar, dailyHint),
            Rows("Auto,Auto,Auto,Auto", Label($"全书正文　{words:N0} 字", 18),
                Columns("Auto,*", Label("全书目标"), book), bookBar, bookHint));
        LayoutBody(Rows("Auto,Auto,*", goals, Columns("Auto,*,Auto,Auto", monthTitle, monthNet, previous, next),
            new ScrollViewer { Content = days }), Act("取消", () => Close()), save);
        daily.TextChanging += (_, _) => Recalculate();
        book.TextChanging += (_, _) => Recalculate();
        RenderMonth();
        Recalculate();
    }

    private void Recalculate()
    {
        static bool Read(TextBox box, out int value) => int.TryParse(box.Text?.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out value) && value <= 1_000_000_000;
        if (!Read(daily, out int day) || !Read(book, out int target))
        {
            Status.Text = "请填写 0 到 10 亿之间的整数。";
            save.IsEnabled = false;
            return;
        }
        static void ShowProgress(long count, int goal, ProgressBar bar, TextBlock hint)
        {
            bar.Value = goal == 0 ? 0 : Math.Clamp(count * 100.0 / goal, 0, 100);
            hint.Text = goal == 0 ? "未设置目标" : count >= goal ? "已达成 · 100%" :
                $"{Math.Floor(bar.Value)}%　·　还需 {goal - count:N0} 字";
        }
        DailyGoal = day;
        BookGoal = target;
        ShowProgress(totals.Net(today), day, dailyBar, dailyHint);
        ShowProgress(words, target, bookBar, bookHint);
        Status.Text = "目标填 0 即可关闭。净增按本机当日的正文编辑统计。";
        save.IsEnabled = true;
    }

    private void RenderMonth()
    {
        monthTitle.Text = $"{month:yyyy 年 M 月}";
        var dates = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(month.AddDays)
            .TakeWhile(d => d <= today).Reverse().ToArray();
        previous.IsEnabled = month > DateOnly.MinValue;
        next.IsEnabled = month.Year != today.Year || month.Month != today.Month;
        monthNet.Text = $"净增 {dates.Sum(d => (decimal)totals.Net(d)):N0} 字　·　正增长 {dates.Count(d => totals.Net(d) > 0)} 天";
        double max = Math.Max(1, dates.Max(d => Math.Abs((double)totals.Net(d))));
        days.Children.Clear();
        var calendar=WritingAids.Calendar(totals,month,today);
        var heat=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*,*,*,*,*,*"),
            RowDefinitions=new RowDefinitions(string.Join(",",Enumerable.Repeat("Auto",calendar[^1].Row+2)))};
        for(int i=0;i<7;i++)
        {
            var title=Ui.Label("一二三四五六日"[i].ToString(),12,true);
            title.TextAlignment=TextAlignment.Center;
            Grid.SetColumn(title,i);heat.Children.Add(title);
        }
        foreach(var day in calendar)
        {
            var label=Ui.Label(day.Caption,12,day.Date==today);
            label.TextAlignment=TextAlignment.Center;
            var cell=new Border { Child=label,Padding=new Avalonia.Thickness(2,6),Margin=new Avalonia.Thickness(2),
                Background=Brush.Parse(day.Color),CornerRadius=new Avalonia.CornerRadius(4),Opacity=day.Future ? .42 : 1};
            ToolTip.SetTip(cell,day.Detail);
            Grid.SetRow(cell,day.Row+1); Grid.SetColumn(cell,day.Column); heat.Children.Add(cell);
        }
        days.Children.Add(heat);
        foreach (var d in dates)
        {
            long net = totals.Net(d);
            var bar = new ProgressBar { Value = Math.Abs((double)net) * 100 / max, Height = 7 };
            if (net < 0) bar.Foreground = Brushes.IndianRed;
            days.Children.Add(Columns("100,*,116", Label(d == today ? "今天" : $"{d:MM 月 dd 日}"), bar,
                Label($"{net:+#,0;-#,0;0} 字")));
        }
    }
}
