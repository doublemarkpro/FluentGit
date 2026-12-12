using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class DevelopmentActivityPage
{
    private static readonly string[] HeatColors = ["#E2E6E3", "#B9E5C5", "#78C992", "#39935E", "#17653C"];
    private readonly Dictionary<DateOnly, Button> heatDays = [];
    private bool ByLines => HeatMetric.SelectedIndex == 1;

    private void InitializeHeatmap()
    {
        ConfigureButton(PrevYear, "上一年"); ConfigureButton(NextYear, "下一年");
        FullYear.Content = L.Text("查看全年");
        Chrome.Name(HeatMetric, L.Text("热力图指标"));
        HeatMetric.ItemsSource = new[] { L.Text("提交次数"), L.Text("改动行数") };
        HeatMetric.SelectedIndex = 0;
        ToolTipService.SetToolTip(HeatMetric, L.Text("改动行数为新增与删除的文本行数之和，跳过合并提交和二进制文件。"));
    }

    private static string LineSummary(IEnumerable<ActivityCommit> items) =>
        L.Format($"新增 {items.Sum(c => c.AddedLines)} 行 · 删除 {items.Sum(c => c.DeletedLines)} 行");

    private async void SelectHeatmap(object sender, RoutedEventArgs args)
    {
        view = ActivityView.Heatmap;
        if (defaultDates)
        {
            DateTime today = DateTime.Today;
            await SetRangeAsync(new(today.Year, 1, 1), DateOnly.FromDateTime(today));
        }
        else if (!haveLineCounts) await ReloadAsync();
        else Render();
    }

    private async Task SetRangeAsync(DateOnly start, DateOnly end, bool countLines = false)
    {
        defaultDates = false;
        settingDates = true;
        try
        {
            StartPicker.Date = start.ToDateTime(TimeOnly.MinValue);
            EndPicker.Date = end.ToDateTime(TimeOnly.MinValue);
        }
        finally { settingDates = false; }
        await ReloadAsync(countLines);
    }

    private async void FullYearClicked(object sender, RoutedEventArgs args) =>
        await SetRangeAsync(new(selectedDay.Year, 1, 1), new(selectedDay.Year, 12, 31));

    private void PreviousYearClicked(object sender, RoutedEventArgs args) => MoveHeatYear(-1);
    private void NextYearClicked(object sender, RoutedEventArgs args) => MoveHeatYear(1);
    private void MoveHeatYear(int delta)
    {
        if (Start is not { } start || End is not { } end || start > end) return;
        var day = selectedDay.AddYears(delta);
        selectedDay = day < start ? start : day > end ? end : day;
        month = FirstOfMonth(selectedDay);
        Render();
    }

    private void MetricChanged(object sender, SelectionChangedEventArgs args)
    {
        if (view == ActivityView.Heatmap) DrawHeatmap();
    }

    private void DrawHeatmap()
    {
        heatDays.Clear(); HeatGrid.Children.Clear();
        HeatGrid.RowDefinitions.Clear(); HeatGrid.ColumnDefinitions.Clear(); HeatLegend.Children.Clear();
        int year = selectedDay.Year;
        HeatYear.Text = year.ToString(Culture);
        bool valid = Start is { } from && End is { } to && from <= to;
        PrevYear.IsEnabled = valid && Start!.Value.Year < year;
        NextYear.IsEnabled = valid && End!.Value.Year > year;
        if (!valid || Busy.IsActive || !Projects.Values.Any(p => p.Selected)) return;
        DateOnly first = new(year, 1, 1), last = new(year, 12, 31);
        if (Start!.Value > first) first = Start.Value;
        if (End!.Value < last) last = End.Value;
        var monthEnd = new DateOnly(year, last.Month, DateTime.DaysInMonth(year, last.Month));
        int firstRow = ((int)first.DayOfWeek + 6) % 7;
        int length = monthEnd.DayNumber - first.DayNumber + 1;
        int weeks = (firstRow + length + 6) / 7;
        HeatGrid.ColumnDefinitions.Add(AutoCol());
        for (int w = 0; w < weeks; w++) HeatGrid.ColumnDefinitions.Add(new() { Width = new(16) });
        HeatGrid.RowDefinitions.Add(AutoRow());
        for (int r = 0; r < 7; r++)
        {
            HeatGrid.RowDefinitions.Add(new() { Height = new(16) });
            if (r % 2 == 0)
                Place(HeatGrid, Label(Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((r + 1) % 7)), 11, Muted), r + 1);
        }
        for (int n = 0; n < length; n++)
        {
            var day = first.AddDays(n);
            int week = (firstRow + n) / 7;
            if ((n == 0 || day.Day == 1) && (n == 0 || week >= 3))
            {
                var label = Label(day.ToString("MMM", Culture), 11, Muted);
                Grid.SetColumnSpan(label, Math.Min(3, weeks - week));
                Place(HeatGrid, label, column: week + 1);
            }
            if (day > last)
            {
                var placeholder = new Border { Background = Brush(HeatColors[0]), Opacity = .55,
                    CornerRadius = new(2), Margin = new(1) };
                string description = day.ToString("yyyy-MM-dd") + " · " + L.Text("统计范围外");
                Chrome.Name(placeholder, description); ToolTipService.SetToolTip(placeholder, description);
                Place(HeatGrid, placeholder, (firstRow + n) % 7 + 1, week + 1);
                continue;
            }
            var items = days[day];
            int count = items.Count();
            long value = ByLines ? items.Sum(c => c.AddedLines + c.DeletedLines) : count;
            int level = ByLines ? value switch { 0 => 0, <= 10 => 1, <= 50 => 2, <= 200 => 3, _ => 4 }
                                : value switch { 0 => 0, 1 => 1, <= 3 => 2, <= 7 => 3, _ => 4 };
            var face = new Border { Background = Brush(HeatColors[level]), CornerRadius = new(2) };
            var cell = new Button { Content = face, MinWidth = 0, MinHeight = 0, Padding = new(0), CornerRadius = new(3),
                BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Tag = day, IsTabStop = day == selectedDay, BorderBrush = day == selectedDay ? Brush(Green) : null };
            string hint = day.ToString("yyyy-MM-dd") + " · " + CommitCount(count) + " · " + LineSummary(items);
            Chrome.Name(cell, hint); ToolTipService.SetToolTip(cell, hint);
            cell.Click += (_, _) => SelectHeatDay(day);
            cell.KeyDown += HeatDayKeyDown;
            heatDays.Add(day, cell); Place(HeatGrid, cell, (firstRow + n) % 7 + 1, week + 1);
        }
        var labels = ByLines ? new[] { "0", "1–10", "11–50", "51–200", "201+" } : ["0", "1", "2–3", "4–7", "8+"];
        for (int i = 0; i < HeatColors.Length; i++)
        {
            var key = Row(3);
            key.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new(2), Background = Brush(HeatColors[i]) });
            key.Children.Add(Label(labels[i], 11, Muted)); HeatLegend.Children.Add(key);
        }
    }

    private void SelectHeatDay(DateOnly day)
    {
        if (heatDays.TryGetValue(selectedDay, out var old)) { old.IsTabStop = false; old.BorderBrush = null; }
        selectedDay = day; month = FirstOfMonth(day);
        var cell = heatDays[day]; cell.IsTabStop = true; cell.BorderBrush = Brush(Green);
        DrawCommitList();
    }

    private void HeatDayKeyDown(object sender, KeyRoutedEventArgs args)
    {
        int delta = args.Key switch { VirtualKey.Up => -1, VirtualKey.Down => 1, VirtualKey.Left => -7, VirtualKey.Right => 7, _ => 0 };
        if (delta == 0 || sender is not Button { Tag: DateOnly current }) return;
        int number = current.DayNumber + delta;
        if (number < Start!.Value.DayNumber || number > End!.Value.DayNumber) return;
        DateOnly day = DateOnly.FromDayNumber(number);
        if (day.Year != selectedDay.Year)
        {
            selectedDay = day; DrawHeatmap();
        }
        SelectHeatDay(day); heatDays[day].Focus(FocusState.Keyboard);
        args.Handled = true;
    }
}
