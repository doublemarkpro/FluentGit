using System.Globalization;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;

namespace FluentGit;

public sealed class ActivityListRow
{
    internal ActivityCommit Commit { get; }
    public string Project { get; }
    public SolidColorBrush Badge { get; }
    public string Heading { get; }
    public Visibility HeadingVisibility => Heading.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Clock => Commit.Time.ToString("HH:mm");
    public string Subject => Commit.Subject.Length == 0 ? L.Text("（无提交主题）") : Commit.Subject;
    public string Author => Commit.Author;
    public string ShortHash => Commit.Hash[..8];

    internal ActivityListRow(ActivityCommit commit, string project, SolidColorBrush badge, string heading)
        => (Commit, Project, Badge, Heading) = (commit, project, badge, heading);
}

internal sealed partial class DevelopmentActivityPage : UserControl
{
    private readonly MainWindow window;
    private Dictionary<string, ActivityRepository> Projects => window.Settings.ActivityRepositories;
    private readonly Dictionary<int, SolidColorBrush> badges = [];
    private readonly Dictionary<string, TextBlock> counts = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ActivityCommit> commits = [];
    private Dictionary<string, int> totals = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<DateOnly, ActivityCommit> days = Array.Empty<ActivityCommit>().ToLookup(c => c.Day);
    private CancellationTokenSource? reading;
    private DateOnly selectedDay = DateOnly.FromDateTime(DateTime.Today);
    private DateOnly month;
    private bool calendar;
    private DateOnly? Start => StartPicker.Date is { } d ? DateOnly.FromDateTime(d.DateTime) : null;
    private DateOnly? End => EndPicker.Date is { } d ? DateOnly.FromDateTime(d.DateTime) : null;
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;
    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    internal DevelopmentActivityPage(MainWindow window)
    {
        this.window = window;
        InitializeComponent();
        TitleText.Text = L.Text("开发活动");
        RepositoriesText.Text = L.Text("统计仓库");
        TimelineButton.Content = L.Text("时间线"); CalendarButton.Content = L.Text("日历");
        StartPicker.Header = L.Text("开始日期"); EndPicker.Header = L.Text("结束日期");
        StartPicker.Language = EndPicker.Language = Culture.Name;
        ConfigureButton(AddButton, "添加仓库"); ConfigureButton(RefreshButton, "刷新");
        ConfigureButton(Previous, "上个月"); ConfigureButton(Next, "下个月");
        StartPicker.Date = DateTime.Today.AddDays(-6); EndPicker.Date = DateTime.Today;
        month = FirstOfMonth(selectedDay);
        StartPicker.DateChanged += async (_, _) => await ReloadAsync();
        EndPicker.DateChanged += async (_, _) => await ReloadAsync();
        Results.SizeChanged += (_, e) => CalendarScroll.MaxHeight = Math.Max(0, e.NewSize.Height * .66);
        Body.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 650;
            RepoWidth.Width = narrow ? new(1, GridUnitType.Star) : new(220);
            AsideHeight.Height = narrow ? new(116) : new(1, GridUnitType.Star);
            NarrowContent.Height = narrow ? new(1, GridUnitType.Star) : new(0);
            Grid.SetColumnSpan(Aside, narrow ? 2 : 1);
            Grid.SetRow(Results, narrow ? 1 : 0); Grid.SetColumn(Results, narrow ? 0 : 1);
            Grid.SetColumnSpan(Results, narrow ? 2 : 1);
        };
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
            if (Projects.ContainsKey(path)) continue;
            bool selected = initial && (openPaths.Contains(path) || openPaths.Count == 0 && !added);
            Projects.Add(path, new("", selected, Projects.Count));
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
    }

    private string ProjectName(string path) => Projects.TryGetValue(path, out var item) && item.Alias.Length > 0
        ? item.Alias : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    private SolidColorBrush ProjectBrush(string path)
    {
        int index = Projects.TryGetValue(path, out var item) ? item.Color : 0;
        if (badges.TryGetValue(index, out var brush)) return brush;
        // Golden-angle spacing keeps newly added projects visually distinct.
        double angle = (index * 137.508 + 200) * Math.PI / 180;
        byte Channel(double offset) => (byte)(133 + 109 * Math.Cos(angle + offset));
        return badges[index] = new(Windows.UI.Color.FromArgb(86, Channel(0), Channel(2 * Math.PI / 3), Channel(4 * Math.PI / 3)));
    }

    private void DrawChoices()
    {
        Choices.Children.Clear(); counts.Clear();
        foreach (var (path, item) in Projects)
        {
            var row = new Grid { ColumnSpacing = 3 };
            row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(AutoCol()); row.ColumnDefinitions.Add(AutoCol());
            var name = Label(ProjectName(path), 13, Ink, true);
            var label = new Border { Background = ProjectBrush(path), CornerRadius = new(4), Padding = new(6,2,6,2), Child = name };
            var names = new StackPanel { Spacing = 2 };
            names.Children.Add(label);
            if (item.Alias.Length != 0) names.Children.Add(Label(Path.GetFileName(path), 11, Muted));
            var check = new CheckBox { IsChecked = item.Selected, Content = names, MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            Chrome.Name(check, ProjectName(path)); ToolTipService.SetToolTip(check, path);
            check.Click += async (_, _) => await window.RunAsync(L.Text("统计仓库"), async () =>
            {
                Projects[path] = Projects[path] with { Selected = check.IsChecked == true };
                window.Settings.Save(); await ReloadAsync();
            });
            Place(row, check);
            var edit = IconButton(L.Text("编辑仓库备注") + " · " + ProjectName(path), "\uE70F",
                async (_, _) => await window.RunAsync(L.Text("编辑仓库备注"), () => RenameAsync(path)));
            counts[path] = Label("", 12, Muted); Place(row, counts[path], column: 1);
            Place(row, edit, column: 2);
            Choices.Children.Add(row);
        }
    }

    private async Task RenameAsync(string path)
    {
        var box = new TextBox { Header = L.Text("显示名称"), Text = Projects[path].Alias,
            PlaceholderText = Path.GetFileName(path), MaxLength = 100 };
        var body = new StackPanel { Spacing = 8, MinWidth = 250 };
        var location = Label(path, 12, Muted); location.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(location); body.Children.Add(box);
        if (!await window.DialogAsync(L.Text("编辑仓库备注"), body, L.Text("保存"))) return;
        Projects[path] = Projects[path] with { Alias = box.Text.Trim() };
        window.Settings.Save(); DrawChoices(); Render();
    }

    private async void AddClicked(object sender, RoutedEventArgs args) => await window.RunAsync(L.Text("添加仓库"), async () =>
    {
        if (await window.PickFolderAsync() is not string path) return;
        var repo = await GitRepository.OpenAsync(path);
        Projects[repo.Root] = Projects.TryGetValue(repo.Root, out var old) ? old with { Selected = true } : new("", true, Projects.Count);
        window.Settings.Save(); DrawChoices(); await ReloadAsync();
    });

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await ReloadAsync();
    private void SelectTimeline(object sender, RoutedEventArgs args) { calendar = false; Render(); }
    private void SelectCalendar(object sender, RoutedEventArgs args) { calendar = true; Render(); }
    private async void OpenCommit(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is ActivityListRow row) await window.OpenActivityCommitAsync(row.Commit);
    }

    private async Task ReloadAsync()
    {
        reading?.Cancel();
        if (Visibility != Visibility.Visible) return;
        using var request = new CancellationTokenSource();
        reading = request;
        try
        {
            var paths = Projects.Where(p => p.Value.Selected).Select(p => p.Key).ToArray();
            var start = Start; var end = End;
            commits = []; days = commits.ToLookup(c => c.Day); totals.Clear();
            string notice = start == null || end == null ? L.Text("请选择开始日期和结束日期。")
                : end < start ? L.Text("结束日期不能早于开始日期。") : paths.Length == 0 ? L.Text("请选择要统计的仓库。") : "";
            SetNotice(notice); Busy.IsActive = notice.Length == 0;
            if (start.HasValue && end >= start && (selectedDay < start || selectedDay > end))
            {
                selectedDay = end.Value; month = FirstOfMonth(selectedDay);
            }
            Render();
            if (notice.Length != 0) return;
            var data = await DevelopmentActivity.ReadAsync(paths, start!.Value, end!.Value, request.Token);
            if (request.IsCancellationRequested) return;
            commits = data.Commits; days = commits.ToLookup(c => c.Day);
            totals = commits.CountBy(c => c.Root, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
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
        CalendarButton.IsChecked = calendar; TimelineButton.IsChecked = !calendar;
        int selected = Projects.Values.Count(p => p.Selected);
        SummaryText.Text = L.Format($"{selected} 个仓库 · {commits.Count} 条提交");
        foreach (var (path, count) in counts)
            count.Text = Projects[path].Selected && !Busy.IsActive ? totals.GetValueOrDefault(path).ToString(Culture) : "";
        CalendarScroll.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;
        CalendarHeight.Height = calendar ? GridLength.Auto : new(0);
        if (calendar) DrawMonth();
        var list = calendar ? days[selectedDay] : commits;
        var rows = new List<ActivityListRow>();
        DateOnly? previous = null;
        foreach (var commit in list)
        {
            string heading = !calendar && commit.Day != previous ? commit.Day.ToString("D", Culture) : "";
            rows.Add(new(commit, ProjectName(commit.Root), ProjectBrush(commit.Root), heading));
            previous = commit.Day;
        }
        ListTitle.Text = (calendar ? selectedDay.ToString("D", Culture) : L.Text("时间线")) + "  ·  " + L.Format($"{rows.Count} 条提交");
        CommitList.ItemsSource = rows;
        EmptyText.Text = rows.Count == 0 && !Busy.IsActive && Notice.Visibility != Visibility.Visible
            ? calendar ? L.Text("这一天没有提交。") : L.Text("所选日期内没有提交。") : "";
    }
}
