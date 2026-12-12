using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    internal Task InsightsAsync() => RunAsync(L.Text("活动仪表盘"), async () =>
    {
        var roots = Settings.ActivityGroups().SelectMany(g => g).Where(p => p.Value.Selected).Select(p => p.Key).ToArray();
        bool fallback = roots.Length == 0;
        if (fallback) roots = sessions.Select(s => s.Repository.Root).Concat(recent.Paths)
            .Where(p => !Settings.HiddenActivityRepositories.Contains(p))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (roots.Length == 0)
        {
            await NoticeAsync(L.Text("活动仪表盘"), L.Text("先打开仓库，或在提交统计中选择仓库。"));
            return;
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        // Cover the full current month, the 14-day trend and 30 days of inactivity.
        var start = today.AddDays(-Math.Max(29, today.Day - 1));
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var width = Math.Clamp(frame.ActualWidth - 128, 272, 795);
        var content = new StackPanel { Width = width, Spacing = 12, Padding = new(0, 0, 14, 0) };
        var status = Label("", 13, Muted);
        var progress = new ProgressBar { Maximum = roots.Length };
        content.Children.Add(status);
        content.Children.Add(progress);
        var dialog = new ContentDialog
        {
            XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Title = L.Text("活动仪表盘"),
            CloseButtonText = L.Text("关闭"),
            Content = new ScrollViewer { MaxHeight = Math.Clamp(frame.ActualHeight - 250, 135, 630), Content = content }
        };
        dialog.Resources["ContentDialogMaxWidth"] = 875d;
        string? open = null;
        var scope = fallback ? L.Text("已打开和最近使用的仓库") : L.Text("提交统计中已勾选");
        int completed = 0;
        void Report() => status.Text = $"{scope}   ·   {completed} / {roots.Length}   ·   {today:d}";
        Report();
        dialog.Closing += (_, _) => lifetime.Cancel();
        dialog.Opened += async (_, _) =>
        {
            try
            {
                // Limit both filesystem probes and numstat subprocesses, including on disconnected drives.
                using var slots = new SemaphoreSlim(4);
                async Task<(DashboardStatus State, IReadOnlyList<ActivityCommit> Commits, string? Error)> Read(string root)
                {
                    await slots.WaitAsync(token);
                    var snapshot = new DashboardStatus(root);
                    try
                    {
                        snapshot = await GitRepository.ReadDashboardAsync(root, token);
                        token.ThrowIfCancellationRequested();
                        if (snapshot.Error != null) return (snapshot, [], snapshot.Error);
                        Settings.ObserveDirty(snapshot, DateTimeOffset.UtcNow);
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(45));
                        var query = timeout.Token;
                        var activity = await Task.Run(() => DevelopmentActivity.ReadAsync([root], start, today,
                            query, includeLineCounts: true), query).WaitAsync(query);
                        return (snapshot, activity.Commits, activity.Errors.Values.FirstOrDefault());
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    { return (snapshot, [], L.Text("读取本地仓库超时，请检查目录是否可用。")); }
                    catch (Exception e) when (e is not OperationCanceledException)
                    { return (snapshot, [], e.Message); }
                    finally
                    {
                        slots.Release();
                        if (!token.IsCancellationRequested) { progress.Value = ++completed; Report(); }
                    }
                }
                var projects = await Task.WhenAll(roots.Select(Read));
                token.ThrowIfCancellationRequested();
                progress.Visibility = Visibility.Collapsed;
                var data = new DevelopmentActivity(projects.SelectMany(p => p.Commits).ToArray(),
                    new Dictionary<string, string>());
                var commits = data.Filter(roots, Settings.DeduplicateActivity, null, out int duplicates);
                if (duplicates > 0) status.Text += "  ·  " + L.Format($"已去重 {duplicates} 条提交");
                var authors = commits.Select(ActivityInsights.AuthorLabel).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                var search = new AutoSuggestBox { PlaceholderText = L.Text("筛选作者姓名或邮箱，留空显示所有人") };
                Chrome.Name(search, search.PlaceholderText);
                var summary = new Border();
                void UpdateSummary()
                {
                    summary.Child = InsightCharts(ActivityInsights.Summarize(commits, today, search.Text), width);
                }
                search.TextChanged += (_, e) =>
                {
                    if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                        search.ItemsSource = authors.Where(a => a.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                            .Take(25).ToArray();
                    UpdateSummary();
                };
                content.Children.Add(search);
                content.Children.Add(summary);
                UpdateSummary();

                var attention = new StackPanel { Spacing = 5 };
                content.Children.Add(Label(L.Text("需要关注的仓库"), 15, Ink, true));
                var help = Label(L.Text("以下状态与作者筛选无关。待推送按当前分支上次获取的上游记录计算。未提交天数从本机首次观察到改动时算起。"), 12, Muted);
                help.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(help);
                content.Children.Add(attention);
                var now = DateTimeOffset.UtcNow;
                foreach (var (state, rows, error) in projects)
                {
                    var issues = new List<string>();
                    if (state.Ahead > 0) issues.Add(L.Format($"待推送 {state.Ahead} 条"));
                    if (error == null && state.HasHead && !rows.Any(c => c.Day > today.AddDays(-30)))
                        issues.Add(L.Text("近 30 天无提交"));
                    if (state.Changes + state.Conflicts > 0 && Settings.DirtySince.TryGetValue(state.Path, out var since) &&
                        (now - since).Days >= 7) issues.Add(L.Format($"未提交至少 {(now - since).Days} 天"));
                    if (error != null) issues.Add(L.Text("未计入统计") + "  ·  " + error);
                    if (issues.Count == 0) continue;
                    var alias = Settings.ActivityRepositories.GetValueOrDefault(state.Path)?.Alias;
                    var caption = string.IsNullOrWhiteSpace(alias) ? Path.GetFileName(state.Path) : alias;
                    var text = caption + "    ·    " + string.Join("    ·    ", issues);
                    var row = new Button
                    {
                        Content = Label(text, 13), HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new(9, 5, 9, 5)
                    };
                    Chrome.Name(row, text);
                    ToolTipService.SetToolTip(row, state.Path + "\n" + text);
                    row.Click += (_, _) => { open = state.Path; dialog.Hide(); };
                    attention.Children.Add(row);
                }
                if (attention.Children.Count == 0)
                    attention.Children.Add(Label(L.Text("没有需要提醒的仓库。"), 13, Green));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    progress.Visibility = Visibility.Collapsed;
                    status.Text = e.Message;
                    status.TextWrapping = TextWrapping.Wrap;
                }
            }
        };
        await dialog.ShowAsync();
        if (open != null) await OpenAsync(open);
    });

    private static StackPanel InsightCharts(ActivityInsights summary, double width)
    {
        var panel = new StackPanel { Spacing = 10 };
        var cards = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        bool stack = width < 495 * CodeTypeface.Interface.Size / 14;
        string[] titles = [L.Text("今天"), L.Text("本周"), L.Text("本月")];
        ActivityTotals[] periods = [summary.Today, summary.Week, summary.Month];
        for (int i = 0; i < periods.Length; i++)
        {
            if (stack) cards.RowDefinitions.Add(AutoRow());
            else cards.ColumnDefinitions.Add(StarCol());
            var stats = periods[i];
            var lines = new StackPanel { Spacing = 4 };
            lines.Children.Add(Label(titles[i], 13, Muted, true));
            var counts = Label(L.Format($"{stats.Commits:N0} 次提交 · {stats.Projects:N0} 个项目"), 15, Ink, true);
            counts.TextWrapping = TextWrapping.Wrap;
            lines.Children.Add(counts);
            var changes = Label($"+{stats.Added:N0}    −{stats.Deleted:N0}", 13, Green);
            changes.TextWrapping = TextWrapping.Wrap;
            ToolTipService.SetToolTip(changes, L.Text("新增行与删除行，不重复计算合并提交。"));
            lines.Children.Add(changes);
            Place(cards, new Border { Background = Brush(Paper), BorderBrush = Brush(Line), BorderThickness = new(1),
                CornerRadius = new(7), Padding = new(11, 8, 11, 8), Child = lines }, stack ? i : 0, stack ? 0 : i);
        }
        panel.Children.Add(cards);
        panel.Children.Add(Label(L.Text("近 14 天提交趋势"), 15, Ink, true));
        var graph = new Grid { ColumnSpacing = 4 };
        int peak = Math.Max(1, summary.Trend.Max(d => d.Count));
        foreach (var (date, count) in summary.Trend)
        {
            var day = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
            var total = Label(count == 0 ? "" : count.ToString(), 11, Ink, true);
            total.HorizontalAlignment = HorizontalAlignment.Center;
            day.Children.Add(total);
            day.Children.Add(new Border { Background = Brush(count == 0 ? Line : Green),
                Height = count == 0 ? 2 : Math.Max(4, 82d * count / peak), MaxWidth = 34, CornerRadius = new(3) });
            var caption = Label(date.ToString(stack ? "dd" : "MM/dd"), 11, Muted);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            day.Children.Add(caption);
            var details = date.ToString("D") + "  ·  " + L.Format($"{count} 条提交");
            ToolTipService.SetToolTip(day, details);
            Chrome.Name(day, details);
            graph.ColumnDefinitions.Add(StarCol());
            Place(graph, day, column: graph.ColumnDefinitions.Count - 1);
        }
        panel.Children.Add(graph);
        return panel;
    }
}
