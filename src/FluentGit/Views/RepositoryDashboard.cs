using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed class RepositoryDashboard : StackPanel
{
    private readonly ComboBox source = new() { MaxWidth = 190 };
    private readonly string[] groups;
    private readonly ComboBox filter = new()
    {
        ItemsSource = new[] { L.Text("全部状态"), L.Text("本地改动"), L.Text("待推送"), L.Text("待接收"), L.Text("有冲突"), L.Text("不可用") },
        SelectedIndex = 0
    };
    private readonly TextBlock progress = Label("", 12, Muted);
    private readonly TextBox search = new() { PlaceholderText = L.Text("搜索仓库名称、备注或路径") };
    private readonly Button fetch = new() { Content = ActionContent(L.Text("批量获取"), "\uEBD3"), IsEnabled = false };
    private readonly StackPanel list = new() { Spacing = 1 };
    private readonly TextBlock empty = Label("", 14, Muted);
    private readonly List<Entry> rows = [];
    private readonly MainWindow window;
    private readonly RecentRepositories recent;
    private readonly Action reloadHome;
    private CancellationTokenSource? loading;
    private int complete;
    private int matches;

    internal RepositoryDashboard(MainWindow window, FrameworkElement page, RecentRepositories recent, Action reloadHome)
    {
        this.window = window;
        this.recent = recent;
        this.reloadHome = reloadHome;
        groups = window.Settings.ActivityGroups().Select(g => g.Key).ToArray();
        source.ItemsSource = new[] { L.Text("最近打开"), L.Text("统计仓库"), L.Text("收藏仓库") }
            .Concat(groups.Select(g => L.Text("项目组") + " · " + (g.Length == 0 ? L.Text("未分组") : g))).ToArray();
        source.SelectedIndex = 0;
        Spacing = 8;
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(StarCol()); header.ColumnDefinitions.Add(AutoCol());
        var title = Row(10);
        title.Children.Add(Label(L.Text("仓库状态"), 21, Ink, true));
        title.Children.Add(progress);
        Place(header, title);
        var actions = Row(4);
        actions.Children.Add(IconButton(L.Text("活动仪表盘"), "\uE9D2",
            async (_, _) => await window.InsightsAsync()));
        Chrome.Name(fetch, L.Text("批量获取"));
        fetch.Click += async (_, _) => await window.RunAsync(L.Text("批量获取"), FetchAsync);
        actions.Children.Add(fetch);
        actions.Children.Add(IconButton(L.Text("刷新本地状态"), "\uE72C", (_, _) => Refresh()));
        Place(header, actions, column: 1);
        Children.Add(header);
        var fields = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        fields.ColumnDefinitions.Add(StarCol()); fields.ColumnDefinitions.Add(AutoCol());
        fields.RowDefinitions.Add(AutoRow()); fields.RowDefinitions.Add(AutoRow());
        Chrome.Name(search, search.PlaceholderText);
        Place(fields, search);
        var controls = Row(6);
        Chrome.Name(source, L.Text("仓库范围"));
        Chrome.Name(filter, L.Text("筛选仓库状态"));
        controls.Children.Add(source); controls.Children.Add(filter);
        Place(fields, controls, column: 1);
        fields.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < 580 * progress.FontSize / 12;
            Grid.SetRow(controls, narrow ? 1 : 0);
            Grid.SetColumn(controls, narrow ? 0 : 1);
            Grid.SetColumnSpan(search, narrow ? 2 : 1);
            Grid.SetColumnSpan(controls, narrow ? 2 : 1);
        };
        Children.Add(fields);
        var hint = Label(L.Text("刷新只读取本地状态。批量获取更新所选远程的分支记录，不合并代码。"), 12, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        Children.Add(hint);
        empty.Margin = new(18, 24, 18, 24);
        var box = new StackPanel();
        box.Children.Add(empty); box.Children.Add(list);
        Children.Add(new Border { Background = Brush(Paper), BorderBrush = Brush(Line), BorderThickness = new(1),
            CornerRadius = new(10), Child = box });

        source.SelectionChanged += (_, _) => Refresh();
        filter.SelectionChanged += (_, _) => Refilter();
        search.TextChanged += (_, _) => Refilter();
        Loaded += (_, _) => { if (page.Visibility == Visibility.Visible) Refresh(); };
        Unloaded += (_, _) => loading?.Cancel();
        page.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (page.Visibility != Visibility.Visible) loading?.Cancel();
        });
    }

    private async Task FetchAsync()
    {
        var scope = rows.Where(row => row.Visibility == Visibility.Visible).Select(row => row.Root).ToArray();
        if (scope.Length == 0 || XamlRoot == null) return;
        fetch.IsEnabled = false;
        try
        {
            if (await BatchFetchDialog.ShowAsync(this, scope) && IsLoaded) Refresh();
        }
        finally { UpdateProgress(); }
    }

    private void Refilter()
    {
        matches = 0;
        foreach (var row in rows) Filter(row);
        UpdateProgress();
    }

    private async void Refresh()
    {
        loading?.Cancel();
        using var request = new CancellationTokenSource();
        loading = request;
        var token = request.Token;
        try
        {
            fetch.IsEnabled = false;
            list.Children.Clear();
            rows.Clear();
            complete = matches = 0;
            var settings = window.Settings;
            int index = source.SelectedIndex;
            IEnumerable<string> scope = index switch
            {
                1 => settings.ActivityGroups().SelectMany(group => group.Select(p => p.Key)),
                2 => settings.FavoriteProjects,
                >= 3 => settings.ActivityRepositories.Where(p => string.Equals(p.Value.Group, groups[index - 3],
                    StringComparison.OrdinalIgnoreCase)).Select(p => p.Key),
                _ => recent.Paths
            };
            var paths = scope.OrderByDescending(settings.FavoriteProjects.Contains).ToArray();
            foreach (string path in paths)
            {
                string alias = settings.ActivityRepositories.GetValueOrDefault(path)?.Alias ?? "";
                var row = new Entry(path, alias, window, Refresh);
                var menu = new MenuFlyout();
                bool pinned = settings.FavoriteProjects.Contains(path);
                menu.Items.Add(Item(pinned ? L.Text("取消收藏") : L.Text("收藏仓库"), () =>
                {
                    if (!settings.FavoriteProjects.Remove(path)) settings.FavoriteProjects.Add(path);
                    settings.Save(); Refresh();
                    return Task.CompletedTask;
                }));
                if (index == 0)
                    menu.Items.Add(Item(L.Text("从最近列表移除"), () => { recent.Forget(path); reloadHome(); return Task.CompletedTask; }));
                var more = IconButton(L.Text("仓库选项"), "\uE712", (_, _) => { });
                more.Flyout = menu;
                Place(row, more, column: 1);
                rows.Add(row);
                Filter(row);
                list.Children.Add(row);
                if (rows.Count % 30 == 0 && rows.Count < paths.Length)
                    await Task.Delay(1, token);
                token.ThrowIfCancellationRequested();
            }
            UpdateProgress();
            using var slots = new SemaphoreSlim(4);
            await Task.WhenAll(rows.Select(async entry =>
            {
                await slots.WaitAsync(token);
                try
                {
                    var status = await GitRepository.ReadDashboardAsync(entry.Root, token);
                    if (token.IsCancellationRequested) return;
                    if (status.Error == null) window.Settings.ObserveDirty(status, DateTimeOffset.UtcNow);
                    entry.Display(status);
                    complete++;
                    if (entry.Visibility == Visibility.Visible) matches--;
                    Filter(entry);
                    UpdateProgress();
                }
                finally { slots.Release(); }
            }));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) progress.Text = ex.Message;
        }
        finally { if (loading == request) loading = null; }
    }

    private void Filter(Entry row)
    {
        var status = row.Status;
        bool show = filter.SelectedIndex switch
        {
            1 => status is { Changes: > 0 },
            2 => status is { Ahead: > 0 },
            3 => status is { Behind: > 0 },
            4 => status is { Conflicts: > 0 },
            5 => status?.Error != null,
            _ => true
        };
        string term = search.Text.Trim();
        show = show && (row.Root.Contains(term.Replace('/', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            || row.Alias.Contains(term, StringComparison.OrdinalIgnoreCase));
        if (show) matches++;
        row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateProgress()
    {
        fetch.IsEnabled = matches > 0 && complete == rows.Count;
        progress.Text = complete < rows.Count ? L.Format($"读取中 {complete}/{rows.Count}") : $"{matches} / {rows.Count}";
        empty.Visibility = matches == 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = complete < rows.Count ? L.Text("正在读取仓库状态…") : rows.Count > 0 ? L.Text("没有符合条件的仓库") :
            source.SelectedIndex == 2 ? L.Text("从仓库选项中选择“收藏仓库”即可固定常用项目。") :
            source.SelectedIndex == 1 ? L.Text("请先在提交统计中添加仓库。") : L.Text("打开过的仓库会显示在这里。");
    }

    private sealed class Entry : Grid
    {
        private readonly TextBlock branch = Label("", 12, Green);
        private readonly TextBlock flags = Label("", 13, Ink, true);
        private readonly TextBlock fetched = Label("", 12, Muted);
        private readonly Button open;
        public string Root { get; }
        public string Alias { get; }
        public DashboardStatus? Status { get; private set; }

        public Entry(string path, string alias, MainWindow window, Action refresh)
        {
            Root = path;
            Alias = alias;
            Padding = new(6, 2, 10, 2);
            ColumnSpacing = 4;
            ColumnDefinitions.Add(StarCol()); ColumnDefinitions.Add(AutoCol());
            var content = new Grid { ColumnSpacing = 12, RowSpacing = 3 };
            content.ColumnDefinitions.Add(StarCol()); content.ColumnDefinitions.Add(StarCol());
            content.RowDefinitions.Add(AutoRow()); content.RowDefinitions.Add(AutoRow());
            var location = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
            location.ColumnDefinitions.Add(AutoCol()); location.ColumnDefinitions.Add(StarCol());
            Place(location, Icon(window.Settings.FavoriteProjects.Contains(path) ? "\uE735" : "\uE8B7", 18, Green));
            var identity = new StackPanel { Spacing = 2 };
            var heading = new Grid { ColumnSpacing = 8 };
            heading.ColumnDefinitions.Add(AutoCol()); heading.ColumnDefinitions.Add(StarCol());
            string name = alias.Length > 0 ? alias : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var title = Label(name.Length == 0 ? path : name, 14, Ink, true);
            heading.SizeChanged += (_, e) => title.MaxWidth = e.NewSize.Width * .65;
            Place(heading, title); Place(heading, branch, column: 1);
            identity.Children.Add(heading); identity.Children.Add(Label(path, 12, Muted));
            Place(location, identity, column: 1);
            Place(content, location);
            var status = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            flags.TextWrapping = TextWrapping.Wrap;
            flags.Text = L.Text("正在读取仓库状态…");
            status.Children.Add(flags); status.Children.Add(fetched);
            Place(content, status, column: 1);
            content.SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < 700 * flags.FontSize / 13;
                Grid.SetColumnSpan(location, narrow ? 2 : 1);
                Grid.SetColumn(status, narrow ? 0 : 1);
                Grid.SetColumnSpan(status, narrow ? 2 : 1);
                Grid.SetRow(status, narrow ? 1 : 0);
                status.Margin = narrow ? new(30, 0, 0, 0) : new(0);
                flags.TextAlignment = fetched.TextAlignment = narrow ? TextAlignment.Left : TextAlignment.Right;
            };
            open = new Button { Content = content, Padding = new(12, 8, 12, 8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Chrome.Name(open, L.Text("打开 ") + path);
            ToolTipService.SetToolTip(open, path);
            open.Click += async (_, _) =>
            {
                if (Status?.Error is { } error)
                {
                    if (await window.DialogAsync(L.Text("不可用"), error, L.Text("刷新本地状态")) && IsLoaded) refresh();
                }
                else await window.OpenAsync(path);
            };
            Place(this, open);
        }

        public void Display(DashboardStatus value)
        {
            Status = value;
            flags.Inlines.Clear();
            void Flag(string text, string color)
            {
                if (flags.Inlines.Count > 0) flags.Inlines.Add(new Run { Text = "   ·   ", Foreground = Brush(Muted) });
                flags.Inlines.Add(new Run { Text = text, Foreground = Brush(color) });
            }
            if (value.Error is { } error)
            {
                Flag(L.Text("不可用"), "#913C38");
                fetched.Text = L.Text("查看详情");
                ToolTipService.SetToolTip(open, Root + "\n" + error);
                return;
            }
            branch.Text = value.Detached ? "HEAD · " + value.Branch : value.Branch;
            if (value.Bare) Flag(L.Text("裸仓库"), Muted);
            if (value.Conflicts > 0) Flag(L.Format($"冲突 {value.Conflicts}"), "#913C38");
            if (value.Changes > 0) Flag(L.Format($"本地改动 {value.Changes}"), Green);
            if (value.Ahead > 0) Flag(L.Format($"待推送 {value.Ahead}"), "#7563AD");
            if (value.Behind > 0) Flag(L.Format($"待接收 {value.Behind}"), "#355E86");
            if (!value.HasHead) Flag(L.Text("暂无提交"), Muted);
            else if (value.Detached) Flag(L.Text("分离头指针"), Muted);
            else if (value.UpstreamMissing) Flag(L.Text("上游不可用"), "#913C38");
            else if (!value.Bare && value.Upstream == null) Flag(L.Text("未设置上游"), Muted);
            if (flags.Inlines.Count == 0) Flag(L.Text("无改动"), Muted);
            fetched.Text = value.LastFetch is { } time ? L.Format($"上次获取 {time.ToLocalTime():yyyy-MM-dd HH:mm}") : L.Text("暂无获取记录");
            ToolTipService.SetToolTip(open, Root + "\n" + branch.Text + (value.Upstream == null ? "" : " → " + value.Upstream)
                + "\n" + flags.Text + "\n" + fetched.Text + "\n" + L.Text("未跟踪目录按一项计，冲突单独统计。"));
        }
    }
}
