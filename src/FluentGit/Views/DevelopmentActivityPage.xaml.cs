using System.Globalization;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Color = Windows.UI.Color;
using static FluentGit.Chrome;

namespace FluentGit;

public sealed class ActivityListRow
{
    internal ActivityCommit Commit { get; }
    public string Project { get; }
    public SolidColorBrush Badge { get; }
    public SolidColorBrush Marker { get; }
    public string Heading { get; }
    public Visibility HeadingVisibility => Heading.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Clock => Commit.Time.ToString("HH:mm");
    public string Subject => Commit.Subject.Length == 0 ? L.Text("（无提交主题）") : Commit.Subject;
    public string Author => Commit.Author;
    public string ShortHash => Commit.Hash[..8];

    internal ActivityListRow(ActivityCommit commit, string project, ProjectColors colors, string heading)
        => (Commit, Project, Badge, Marker, Heading) = (commit, project, colors.Fill, colors.Marker, heading);
}

internal sealed record ProjectColors(SolidColorBrush Fill, SolidColorBrush Marker);

internal sealed partial class DevelopmentActivityPage : UserControl
{
    private readonly MainWindow window;
    private Dictionary<string, ActivityRepository> Projects => window.Settings.ActivityRepositories;
    private readonly Dictionary<string, ProjectColors> badges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> counts = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ActivityCommit> commits = [];
    private DevelopmentActivity? activity;
    private int duplicates;
    private HashSet<string> authors = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> totals = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<DateOnly, ActivityCommit> days = Array.Empty<ActivityCommit>().ToLookup(c => c.Day);
    private CancellationTokenSource? reading;
    private DateOnly selectedDay = DateOnly.FromDateTime(DateTime.Today);
    private DateOnly month;
    private enum ActivityView { Timeline, Calendar, Heatmap }
    private ActivityView view;
    private bool defaultDates = true, settingDates, haveLineCounts;
    private DateOnly? Start => StartPicker.Date is { } d ? DateOnly.FromDateTime(d.DateTime) : null;
    private DateOnly? End => EndPicker.Date is { } d ? DateOnly.FromDateTime(d.DateTime) : null;
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;
    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);
    private static string CommitCount(int count) => count == 1 ? L.Text("1 条提交") : L.Format($"{count} 条提交");

    internal DevelopmentActivityPage(MainWindow window)
    {
        this.window = window;
        InitializeComponent();
        MonthHost.Child = monthGrid;
        TitleText.Text = L.Text("提交统计");
        RepositoriesText.Text = L.Text("统计仓库");
        ConfigureViewButton(TimelineButton, "时间线", Symbol.List);
        ConfigureViewButton(CalendarButton, "日历", Symbol.Calendar);
        ConfigureViewButton(HeatmapButton, "热力图", Symbol.ViewAll);
        InitializeHeatmap();
        StartLabel.Text = L.Text("开始日期"); EndLabel.Text = L.Text("结束日期");
        Chrome.Name(StartPicker, StartLabel.Text); Chrome.Name(EndPicker, EndLabel.Text);
        StartPicker.Language = EndPicker.Language = Culture.Name;
        ConfigureButton(AddButton, "添加仓库"); ConfigureButton(RefreshButton, "刷新");
        ConfigureButton(FiltersButton, "统计筛选");
        ConfigureButton(ReportButton, "工作报告");
        ReportLabel.Text = L.Text("工作报告");
        ConfigureButton(ScanButton, "扫描目录，批量添加仓库");
        ConfigureButton(Previous, "上个月"); ConfigureButton(Next, "下个月");
        StartPicker.Date = DateTime.Today.AddDays(-6); EndPicker.Date = DateTime.Today;
        month = FirstOfMonth(selectedDay);
        StartPicker.DateChanged += DatesChanged;
        EndPicker.DateChanged += DatesChanged;
        Results.SizeChanged += (_, e) =>
        {
            double height = e.NewSize.Height;
            HeatmapScroll.MaxHeight = CalendarScroll.MaxHeight = height - Math.Min(144, height * .32);
        };
        Body.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 650;
            RepoWidth.Width = narrow ? new(1, GridUnitType.Star) : new(220);
            AsideHeight.Height = narrow ? new(116) : new(1, GridUnitType.Star);
            NarrowContent.Height = narrow ? new(1, GridUnitType.Star) : new(0);
            Grid.SetColumnSpan(Aside, narrow ? 2 : 1);
            Grid.SetRow(MainPane, narrow ? 1 : 0); Grid.SetColumn(MainPane, narrow ? 0 : 1);
            Grid.SetColumnSpan(MainPane, narrow ? 2 : 1);
            Body.RowSpacing = narrow ? 8 : 0;
        };
        MainPane.SizeChanged += (_, _) => FitHeader();
        StartLabel.RegisterPropertyChangedCallback(TextBlock.FontSizeProperty, (_, _) => FitHeader());
    }

    private void FitHeader()
    {
        double width = MainPane.ActualWidth;
        if (width <= 0) return;
        double scale = Math.Max(1, StartLabel.FontSize / 13);
        bool stack = width < 680 * scale;
        Grid.SetRow(ViewModes, stack ? 1 : 0); Grid.SetColumn(ViewModes, stack ? 0 : 1);
        Grid.SetColumnSpan(ViewModes, stack ? 2 : 1);
        StartGroup.Orientation = EndGroup.Orientation = stack ? Orientation.Vertical : Orientation.Horizontal;
        bool compact = width < 535 * scale;
        ReportLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        StartPicker.Width = EndPicker.Width = Math.Clamp((width - (compact ? 200 : 270)) / 2, 60, 138 * scale);
    }

    private static void ConfigureViewButton(ToggleButton button, string title, Symbol icon)
    {
        string name = L.Text(title);
        var content = Row(6);
        content.Children.Add(new FontIcon { Glyph = ((char)icon).ToString(), FontSize = 15 });
        content.Children.Add(UiText.AtSize(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }, 13));
        button.Content = content; Chrome.Name(button, name);
        foreach (string state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
        {
            button.Resources["ToggleButtonBackground" + state] = Brush(Tint);
            button.Resources["ToggleButtonForeground" + state] = Brush(Green);
            button.Resources["ToggleButtonBorderBrush" + state] = Brush(Green);
        }
    }

    private static void ConfigureButton(Button button, string text)
    {
        Chrome.Name(button, L.Text(text)); ToolTipService.SetToolTip(button, L.Text(text));
    }

    internal async Task ActivateAsync(IEnumerable<string> open, IEnumerable<string> recent)
    {
        var openPaths = open.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool initial = Projects.Count == 0;
        bool added = false;
        foreach (string path in openPaths.Concat(recent))
        {
            if (Projects.ContainsKey(path) || window.Settings.HiddenActivityRepositories.Contains(path)) continue;
            bool selected = initial && (openPaths.Contains(path) || openPaths.Count == 0 && !added);
            window.Settings.AddActivityRepository(path);
            Projects[path] = Projects[path] with { Selected = selected };
            added = true;
        }
        if (added) window.Settings.Save();
        DrawChoices();
        await ReloadAsync();
    }

    internal void Deactivate()
    {
        Visibility = Visibility.Collapsed;
        reading?.Cancel();
        scanning?.Cancel();
    }

    private string ProjectName(string path) => Projects.TryGetValue(path, out var item) && item.Alias.Length > 0
        ? item.Alias : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    private static Color AutomaticColor(int index)
    {
        // Golden-angle spacing keeps newly added projects visually distinct.
        double angle = (index * 137.508 + 200) * Math.PI / 180;
        byte Channel(double offset) => (byte)(133 + 109 * Math.Cos(angle + offset));
        return Windows.UI.Color.FromArgb(255, Channel(0), Channel(2 * Math.PI / 3), Channel(4 * Math.PI / 3));
    }

    private ProjectColors ColorsFor(string path)
    {
        if (badges.TryGetValue(path, out var colors)) return colors;
        Projects.TryGetValue(path, out var item);
        var rgb = TryAccent(item?.HighlightColor, out var custom) ? custom : AutomaticColor(item?.Color ?? 0);
        return badges[path] = new(new(Windows.UI.Color.FromArgb(56, rgb.R, rgb.G, rgb.B)), new(rgb));
    }

    private Border ProjectBadge(string path, double fontSize)
    {
        var colors = ColorsFor(path);
        return new() { Background = colors.Fill, BorderBrush = colors.Marker, BorderThickness = new(3,0,0,0),
            CornerRadius = new(3), Padding = new(5,1,5,1), HorizontalAlignment = HorizontalAlignment.Left,
            Child = Label(ProjectName(path), fontSize, Ink, true) };
    }

    private void DrawChoices()
    {
        Choices.Children.Clear(); counts.Clear();
        var groups = window.Settings.ActivityGroups().ToArray();
        foreach (var group in groups)
        {
            if (groups.Length > 1 || group.Key.Length > 0)
            {
                var heading = Label(group.Key.Length > 0 ? group.Key : L.Text("未分组"), 12, Muted, true);
                heading.Margin = new(4, 7, 0, 2);
                Choices.Children.Add(heading);
            }
            var paths = group.Select(p => p.Key).ToArray();
            for (int index = 0; index < paths.Length; index++)
                DrawChoice(paths[index], index > 0 ? paths[index - 1] : null, index + 1 < paths.Length ? paths[index + 1] : null);
        }
    }

    private void DrawChoice(string path, string? above, string? below)
    {
        var item = Projects[path];
        var row = new Grid { ColumnSpacing = 3 };
        row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(AutoCol()); row.ColumnDefinitions.Add(AutoCol());
        // Keep each row on one line, including repositories with an alias.
        string name = ProjectName(path);
        string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string title = folder.Length > 0 && name != folder ? $"{name} · {folder}" : name;
        var badge = ProjectBadge(path, 13);
        badge.CanDrag = true;
        var check = new CheckBox { IsChecked = item.Selected, Content = badge, MinWidth = 0, Margin = new(0, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        Chrome.Name(check, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(check, path);
        ToolTipService.SetToolTip(check, title + "\n" + path + "\n" + L.Text("拖动名称排序或在标签栏打开，右键管理仓库。"));
        var menu = new MenuFlyout();
        menu.Items.Add(Item(L.Text("在标签页中打开仓库"), () => window.OpenAsync(path)));
        ConfigureProjectActions(row, menu, path, above, below);
        check.ContextFlyout = menu;
        badge.DragStarting += (_, e) =>
        {
            e.AllowedOperations = DataPackageOperation.Link;
            e.Data.RequestedOperation = DataPackageOperation.Link;
            e.Data.SetData(MainWindow.ActivityRepositoryFormat, path);
        };
        void ToggleFromName(object sender, RoutedEventArgs args) => check.IsChecked = check.IsChecked != true;
        badge.Tapped += ToggleFromName;
        badge.DoubleTapped += ToggleFromName;
        async void SelectionChanged(object sender, RoutedEventArgs args) => await window.RunAsync(L.Text("统计仓库"), async () =>
        {
            Projects[path] = Projects[path] with { Selected = check.IsChecked == true };
            window.Settings.Save(); await ReloadAsync();
        });
        check.Checked += SelectionChanged;
        check.Unchecked += SelectionChanged;
        Place(row, check);
        var edit = IconButton(L.Text("编辑名称和颜色") + " · " + name, "\uE70F",
            async (_, _) => await window.RunAsync(L.Text("编辑名称和颜色"), () => EditProjectAsync(path)));
        counts[path] = Label("", 12, Muted); Place(row, counts[path], column: 1);
        Place(row, edit, column: 2);
        Choices.Children.Add(row);
    }

    private async Task EditProjectAsync(string path)
    {
        var box = new TextBox { Header = L.Text("显示名称"), Text = Projects[path].Alias,
            PlaceholderText = Path.GetFileName(path), MaxLength = 100 };
        var body = new StackPanel { Spacing = 8, MinWidth = 250 };
        var location = Label(path, 12, Muted); location.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(location); body.Children.Add(box);
        var group = new TextBox { Header = L.Text("分组"), Text = Projects[path].Group ?? "", MaxLength = 60,
            PlaceholderText = L.Text("留空为未分组") };
        body.Children.Add(group);
        var original = Projects[path];
        var automatic = AutomaticColor(original.Color);
        var color = TryAccent(original.HighlightColor, out var custom) ? custom : automatic;
        var picker = new ColorPicker { Color = color, IsAlphaEnabled = false, IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = true, IsHexInputVisible = true };
        var swatch = new SolidColorBrush(color);
        var hex = Label("", 13);
        var preview = Row();
        preview.Children.Add(new Border { Width = 22, Height = 16, CornerRadius = new(3), Background = swatch,
            BorderBrush = Brush(Line), BorderThickness = new(1) });
        preview.Children.Add(hex);
        var pick = new Button { Content = preview, Flyout = new Flyout { Content = picker } };
        ConfigureButton(pick, "仓库高亮颜色");
        string? chosen = original.HighlightColor;
        var reset = new Button { Content = L.Text("自动配色") };
        void Preview()
        {
            var value = picker.Color;
            swatch.Color = value; hex.Text = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
            reset.IsEnabled = chosen != null;
        }
        picker.ColorChanged += (_, e) => { chosen = $"#{e.NewColor.R:X2}{e.NewColor.G:X2}{e.NewColor.B:X2}"; Preview(); };
        reset.Click += (_, _) => { picker.Color = automatic; chosen = null; Preview(); };
        Preview();
        var controls = Row(); controls.Children.Add(pick); controls.Children.Add(reset);
        body.Children.Add(Label(L.Text("仓库高亮颜色"), 14)); body.Children.Add(controls);
        if (!await window.DialogAsync(L.Text("编辑名称、颜色和分组"), body, L.Text("保存"))) return;
        Projects[path] = Projects[path] with { Alias = box.Text.Trim(), Group = group.Text.Trim(), HighlightColor = chosen };
        badges.Remove(path);
        window.Settings.Save(); DrawChoices(); ApplyFilters(); Render();
    }

    private async void AddClicked(object sender, RoutedEventArgs args) => await window.RunAsync(L.Text("添加仓库"), async () =>
    {
        if (await window.PickFolderAsync() is not string path) return;
        var repo = await GitRepository.OpenAsync(path);
        await AddProjectsAsync([repo.Root]);
    });

    private async Task AddProjectsAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths) window.Settings.AddActivityRepository(path);
        window.Settings.Save();
        DrawChoices();
        await ReloadAsync();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await ReloadAsync();
    private void SelectTimeline(object sender, RoutedEventArgs args) { view = ActivityView.Timeline; Render(); }
    private void SelectCalendar(object sender, RoutedEventArgs args) { view = ActivityView.Calendar; Render(); }
    private async void DatesChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (settingDates) return;
        defaultDates = false;
        await ReloadAsync();
    }
    private async void OpenCommit(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is ActivityListRow row) await window.OpenActivityCommitAsync(row.Commit);
    }

    private async Task ReloadAsync(bool countLines = false)
    {
        reading?.Cancel();
        if (Visibility != Visibility.Visible) return;
        using var request = new CancellationTokenSource();
        reading = request;
        try
        {
            var paths = Projects.Where(p => p.Value.Selected).Select(p => p.Key).ToArray();
            var start = Start; var end = End;
            bool includeLines = countLines || view == ActivityView.Heatmap;
            haveLineCounts = false;
            activity = null; ApplyFilters();
            string notice = start == null || end == null ? L.Text("请选择开始日期和结束日期。")
                : end < start ? L.Text("结束日期不能早于开始日期。") : paths.Length == 0 ? L.Text("请选择要统计的仓库。") : "";
            SetNotice(notice); Busy.IsActive = notice.Length == 0;
            if (start.HasValue && end >= start && (selectedDay < start || selectedDay > end))
            {
                selectedDay = end.Value; month = FirstOfMonth(selectedDay);
            }
            Render();
            if (notice.Length != 0) return;
            var data = await DevelopmentActivity.ReadAsync(paths, start!.Value, end!.Value, request.Token, includeLineCounts: includeLines);
            if (request.IsCancellationRequested) return;
            activity = data;
            ApplyFilters();
            haveLineCounts = includeLines;
            SetNotice(string.Join("\n", data.Errors.Select(p => ProjectName(p.Key) + " · " + p.Value)));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) SetNotice(ex.Message); }
        finally
        {
            if (reading == request)
            {
                reading = null; Busy.IsActive = false;
                if (Visibility == Visibility.Visible) Render();
            }
        }
    }

    private void SetNotice(string text)
    {
        Notice.Text = text; Notice.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Render()
    {
        bool calendar = view == ActivityView.Calendar, heatmap = view == ActivityView.Heatmap;
        CalendarButton.IsChecked = calendar; HeatmapButton.IsChecked = heatmap; TimelineButton.IsChecked = view == ActivityView.Timeline;
        Busy.Visibility = Busy.IsActive ? Visibility.Visible : Visibility.Collapsed;
        int selected = Projects.Values.Count(p => p.Selected);
        ReportButton.IsEnabled = selected > 0 && !Busy.IsActive;
        SummaryText.Text = L.Format($"{selected} 个仓库 · {commits.Count} 条提交")
            + (duplicates > 0 ? L.Format($" · 已去重 {duplicates} 条") : "")
            + (authors.Count > 0 ? L.Format($" · 已选 {authors.Count} 个邮箱") : "");
        SummaryText.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(SummaryText, SummaryText.Text);
        foreach (var (path, count) in counts)
            count.Text = Projects[path].Selected && !Busy.IsActive ? totals.GetValueOrDefault(path).ToString(Culture) : "";
        CalendarScroll.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;
        HeatmapScroll.Visibility = heatmap ? Visibility.Visible : Visibility.Collapsed;
        CalendarHeight.Height = calendar || heatmap ? GridLength.Auto : new(0);
        if (calendar) DrawMonth();
        if (heatmap) DrawHeatmap();
        DrawCommitList();
    }

    private void DrawCommitList()
    {
        bool daily = view != ActivityView.Timeline;
        var list = daily ? days[selectedDay] : commits;
        var rows = new List<ActivityListRow>();
        DateOnly? previous = null;
        foreach (var commit in list)
        {
            string heading = !daily && commit.Day != previous
                ? commit.Day.ToString("D", Culture) + "  ·  " + CommitCount(days[commit.Day].Count()) : "";
            rows.Add(new(commit, ProjectName(commit.Root), ColorsFor(commit.Root), heading));
            previous = commit.Day;
        }
        ListTitle.Visibility = daily ? Visibility.Visible : Visibility.Collapsed;
        if (daily) ListTitle.Text = selectedDay.ToString("D", Culture) + "  ·  " + CommitCount(rows.Count);
        if (view == ActivityView.Heatmap && haveLineCounts) ListTitle.Text += "  ·  " + LineSummary(days[selectedDay]);
        CommitList.ItemsSource = rows;
        EmptyText.Text = rows.Count == 0 && !Busy.IsActive && Notice.Visibility != Visibility.Visible
            ? daily ? L.Text("这一天没有提交。") : L.Text("所选日期内没有提交。") : "";
    }
}
