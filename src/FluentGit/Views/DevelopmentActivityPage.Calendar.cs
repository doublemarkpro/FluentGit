using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class DevelopmentActivityPage
{
    private readonly CalendarDaysPanel monthGrid = new();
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
        monthGrid.Children.Clear();
        if (Weekdays.Children.Count == 0)
        {
            for (int i = 0; i < 7; i++)
            {
                Weekdays.ColumnDefinitions.Add(StarCol());
                var label = Label(Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((i + 1) % 7)), 12, Muted);
                label.Margin = new(4, 0, 0, 0); Place(Weekdays, label, column: i);
            }
        }
        monthGrid.FirstColumn = ((int)month.DayOfWeek + 6) % 7;
        int count = DateTime.DaysInMonth(month.Year, month.Month);
        for (int i = 0; i < count; i++)
        {
            var date = month.AddDays(i);
            bool enabled = valid && date >= Start && date <= End;
            var items = new StackPanel { Spacing = 2 };
            items.Children.Add(Label(date.Day.ToString(Culture), 12, date == selectedDay ? Green : Ink, date == selectedDay));
            var names = new List<string>();
            foreach (var root in days[date].Select(c => c.Root).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(ProjectName))
            {
                string name = ProjectName(root);
                names.Add(name);
                var chip = ProjectBadge(root, 11);
                ToolTipService.SetToolTip(chip, name); items.Children.Add(chip);
            }
            var button = new Button { Content = items, MinWidth = 0, MinHeight = 80, IsEnabled = enabled,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new(6,4,6,6), Background = Brush(date == selectedDay ? Tint : Paper),
                BorderBrush = Brush(date == selectedDay ? Green : Line), Opacity = enabled ? 1 : .45 };
            Chrome.Name(button, date.ToString("yyyy-MM-dd") + (names.Count > 0 ? " · " + string.Join(", ", names) : ""));
            button.Click += (_, _) => { selectedDay = date; Render(); };
            monthGrid.Children.Add(button);
        }
    }
}

// The month scrolls vertically. Measure the busiest cell at the actual column width so that
// every week has the same height, including when the interface font or repository count changes.
internal sealed partial class CalendarDaysPanel : Panel
{
    internal int FirstColumn { get; set; }
    private const int Columns = 7, Gap = 2;
    private double cellHeight;
    private static double CellWidth(double width) => Math.Max(0, (width - (Columns - 1) * Gap) / Columns);

    protected override Size MeasureOverride(Size availableSize)
    {
        var constraint = new Size(CellWidth(availableSize.Width), double.PositiveInfinity);
        cellHeight = 0;
        double widest = 0;
        foreach (var child in Children)
        {
            child.Measure(constraint);
            cellHeight = Math.Max(cellHeight, child.DesiredSize.Height);
            widest = Math.Max(widest, child.DesiredSize.Width);
        }
        int rows = (FirstColumn + Children.Count + Columns - 1) / Columns;
        return new(double.IsFinite(availableSize.Width) ? availableSize.Width : Columns * widest + (Columns - 1) * Gap,
            rows * cellHeight + Math.Max(0, rows - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = CellWidth(finalSize.Width);
        for (int i = 0; i < Children.Count; i++)
        {
            int index = FirstColumn + i;
            Children[i].Arrange(new Rect((index % Columns) * (width + Gap), (index / Columns) * (cellHeight + Gap), width, cellHeight));
        }
        return finalSize;
    }
}
