using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryBrowser
{
    private async Task<FrameworkElement> ActivityPanelAsync(int id, RepositorySnapshot state)
    {
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(Label(L.Text("提交活动"), 18, Ink, true));
        var filters = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        var period = new ComboBox { Header = L.Text("周期"), ItemsSource = new[] { L.Text("近 12 周"), L.Text("近 12 个月") }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var refs = state.Branches.Select(b => (b.Remote ? "refs/remotes/" : "refs/heads/") + b.Name).ToArray();
        var branches = new ComboBox { Header = L.Text("分支"), HorizontalAlignment = HorizontalAlignment.Stretch };
        branches.Items.Add(L.Text("所有引用")); foreach (var b in state.Branches) branches.Items.Add(b.Name); branches.SelectedIndex = 0;
        var authors = new ComboBox { Header = L.Text("作者"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var combo in new[] { period, branches, authors })
        {
            combo.Margin = new(0, 0, 10, 4);
            combo.SelectionChanged += (_, _) => ToolTipService.SetToolTip(combo, combo.SelectedItem?.ToString());
            filters.Children.Add(combo);
        }
        void FitFilters() => filters.ItemWidth = Math.Min(Math.Max(1, section.ActualWidth), Math.Max(180, 200 * period.FontSize / 14));
        filters.ItemWidth = 200;
        section.SizeChanged += (_, _) => FitFilters();
        period.RegisterPropertyChangedCallback(Control.FontSizeProperty, (_, _) => FitFilters());
        section.Children.Add(filters);
        var caption = Label("", 13, Muted); caption.TextWrapping = TextWrapping.Wrap;
        section.Children.Add(caption);
        var chart = new Grid { ColumnSpacing = 3, Height = 155, MinWidth = 385 };
        var plot = new ScrollViewer { Content = chart, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        plot.SizeChanged += (_, e) => chart.Width = Math.Max(chart.MinWidth, e.NewSize.Width);
        section.Children.Add(plot);
        var detail = Label("", 12, Muted);
        detail.TextWrapping = TextWrapping.Wrap; detail.TextTrimming = TextTrimming.None;
        detail.Visibility = Visibility.Collapsed; section.Children.Add(detail);
        RepositoryActivity? series = null;
        CancellationTokenSource? active = null;
        bool binding = false;
        section.Unloaded += (_, _) => active?.Cancel();
        void Draw()
        {
            if (binding || series is null || version != id) return;
            chart.Children.Clear(); chart.ColumnDefinitions.Clear(); detail.Visibility = Visibility.Collapsed;
            var filter = authors.SelectedItem as ActivityAuthor;
            var values = series.Buckets.Select(b => b.Count(filter)).ToArray();
            var largest = Math.Max(1, values.Max());
            caption.Text = L.Format($"{series.Buckets[0].Start:yyyy/MM/dd} – {series.Buckets[^1].End:yyyy/MM/dd}  ·  共 {values.Sum():N0} 次提交（本地提交日期）");
            for (var i = 0; i < values.Length; i++)
            {
                var bucket = series.Buckets[i]; var value = values[i];
                chart.ColumnDefinitions.Add(StarCol());
                var body = new Grid();
                body.RowDefinitions.Add(StarRow()); body.RowDefinitions.Add(AutoRow());
                var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 3, Margin = new(3, 0, 3, 0) };
                var count = Label(value.ToString("N0"), 11, value > 0 ? Ink : Muted); count.HorizontalAlignment = HorizontalAlignment.Center;
                column.Children.Add(count);
                column.Children.Add(new Border { Height = value == 0 ? 1 : Math.Max(3, 91.0 * value / largest), Background = Brush(value == 0 ? Line : Green), CornerRadius = new(3, 3, 0, 0) });
                Place(body, column);
                var tick = Label(period.SelectedIndex == 0 ? $"{bucket.Start:M/d}" : L.Format($"{bucket.Start.Month}月"), 11, Muted);
                tick.HorizontalAlignment = HorizontalAlignment.Center; tick.Margin = new(0, 5, 0, 0);
                Place(body, tick, row: 1);
                var bar = new Button { Content = body, Background = Brush(CanvasColor), BorderThickness = new(0), Padding = new(0, 3, 0, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
                var label = L.Format($"{bucket.Start:yyyy/MM/dd} – {bucket.End:yyyy/MM/dd}，共 {value:N0} 次提交");
                Name(bar, label); ToolTipService.SetToolTip(bar, label);
                bar.Click += (_, _) =>
                {
                    var byAuthor = bucket.ByAuthor.Where(kv => filter is null || kv.Key == filter).OrderByDescending(kv => kv.Value);
                    detail.Text = label + "  " + string.Join(" · ", byAuthor.Select(kv => $"{kv.Key.Name} {kv.Value:N0}"));
                    detail.Visibility = Visibility.Visible;
                };
                Place(chart, bar, column: i);
            }
        }
        async Task ReloadAsync()
        {
            active?.Cancel();
            using var mine = new CancellationTokenSource(); active = mine;
            var previous = authors.SelectedItem as ActivityAuthor;
            var revision = branches.SelectedIndex > 0 ? refs[branches.SelectedIndex - 1] : null;
            try
            {
                var next = await repo.ActivityAsync((ActivityPeriod)period.SelectedIndex, revision, cancellationToken: mine.Token);
                if (id != version || mine.IsCancellationRequested) return;
                series = next; binding = true;
                authors.Items.Clear(); authors.Items.Add(L.Text("所有作者"));
                foreach (var a in series.Authors) authors.Items.Add(a);
                authors.SelectedIndex = previous is null ? 0 : Array.IndexOf(series.Authors.ToArray(), previous) + 1;
                binding = false; Draw();
            }
            catch (OperationCanceledException) when (mine.IsCancellationRequested) { }
            finally { if (active == mine) active = null; }
        }
        await ReloadAsync();
        authors.SelectionChanged += (_, _) => Draw();
        period.SelectionChanged += async (_, _) => await window.RunAsync(L.Text("提交活动"), ReloadAsync);
        branches.SelectionChanged += async (_, _) => await window.RunAsync(L.Text("提交活动"), ReloadAsync);
        return section;
    }
}
