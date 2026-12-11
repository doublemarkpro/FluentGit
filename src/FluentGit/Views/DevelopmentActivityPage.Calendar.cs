using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class DevelopmentActivityPage
{
    private void PreviousClicked(object sender, RoutedEventArgs args) => MoveMonth(-1);
    private void NextClicked(object sender, RoutedEventArgs args) => MoveMonth(1);

    private void MoveMonth(int delta)
    {
        var nextMonth = month.AddMonths(delta);
        var day = new DateOnly(nextMonth.Year, nextMonth.Month,
            Math.Min(selectedDay.Day, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month)));
        selectedDay = day < Start ? Start!.Value : day > End ? End!.Value : day;
        month = nextMonth;
        Render();
    }

    private void DrawMonth()
    {
        MonthLabel.Text = month.ToString("Y", Culture);
        bool valid = Start is { } start && End is { } end && start <= end;
        Previous.IsEnabled = valid && month > FirstOfMonth(Start!.Value);
        Next.IsEnabled = valid && month < FirstOfMonth(End!.Value);
        MonthGrid.Children.Clear(); MonthGrid.RowDefinitions.Clear();
        if (MonthGrid.ColumnDefinitions.Count == 0)
            for (int i = 0; i < 7; i++) MonthGrid.ColumnDefinitions.Add(StarCol());
        MonthGrid.RowDefinitions.Add(AutoRow());
        for (int i = 0; i < 7; i++)
        {
            var label = Label(Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((i + 1) % 7)), 12, Muted);
            label.Margin = new(4, 0, 0, 0); Place(MonthGrid, label, column: i);
        }
        int offset = ((int)month.DayOfWeek + 6) % 7;
        int count = DateTime.DaysInMonth(month.Year, month.Month);
        for (int i = 0; i < count; i++)
        {
            var date = month.AddDays(i);
            int index = i + offset, week = 1 + index / 7;
            if (MonthGrid.RowDefinitions.Count <= week) MonthGrid.RowDefinitions.Add(AutoRow());
            bool enabled = valid && date >= Start && date <= End;
            var items = new StackPanel { Spacing = 2 };
            items.Children.Add(Label(date.Day.ToString(Culture), 12, date == selectedDay ? Green : Ink, date == selectedDay));
            var names = new List<string>();
            foreach (var root in days[date].Select(c => c.Root).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(ProjectName))
            {
                string name = ProjectName(root);
                names.Add(name);
                var chip = new Border { Child = Label(name, 11), Padding = new(4,1,4,1), CornerRadius = new(3), Background = ProjectBrush(root) };
                ToolTipService.SetToolTip(chip, name); items.Children.Add(chip);
            }
            var button = new Button { Content = items, MinWidth = 0, MinHeight = 46, IsEnabled = enabled,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new(4,2,4,4), Background = Brush(date == selectedDay ? Tint : Paper),
                BorderBrush = Brush(date == selectedDay ? Green : Line), Opacity = enabled ? 1 : .45 };
            Chrome.Name(button, date.ToString("yyyy-MM-dd") + (names.Count > 0 ? " · " + string.Join(", ", names) : ""));
            button.Click += (_, _) => { selectedDay = date; Render(); };
            Place(MonthGrid, button, week, index % 7);
        }
    }
}
