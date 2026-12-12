using FluentGit.Core;
using FluentGit.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryPage : Grid
{
    private readonly MainWindow window;
    private readonly Grid workspace = new();
    private SimpleModeView? simple;
    internal bool IsSimple { get; private set; }
    private readonly StackPanel links = new() { Spacing = 3, Padding = new(10, 9, 10, 15) };
    private readonly Dictionary<(string View, string? Reference), Action<bool>> sidebarSelections = [];
    private (string View, string? Reference)? selectedLink;
    private readonly ContentControl panel = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly HistoryView history = new();
    private readonly ChangesView changes = new();
    private readonly RepositoryBrowser browser;
    private readonly HashSet<string> folded = [];
    private readonly HashSet<string> foldedSearchRemotes = [];
    private readonly HashSet<string> pinned = [];
    private readonly TextBox refFilter = new() { PlaceholderText = L.Text("筛选引用"), MinWidth = 0 };
    private IReadOnlyList<GitWorktree> worktrees = [];
    private IReadOnlyList<SubmoduleLink> submodules = [];
    private string? superproject;
    private readonly TextBlock head = Label("", 13, Green, true);
    private readonly ColumnDefinition navColumn = new() { Width = new(219) };
    private readonly AppBarButton fetch = new(), pull = new(), push = new(), branch = new(), stash = new();
    private string view = "history";
    private string? revision;
    private int refreshId;
    private bool boundChanges, navVisible = true;
    private double sidebarWidth = 219;
    internal double SidebarWidth => sidebarWidth;
    internal const double CompactCommandWidth = 32;
    internal Grid BranchIndicator { get; } = new() { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
    internal CommandBar Toolbar { get; } = new() { Background = Brush(CanvasColor),
        DefaultLabelPosition = CommandBarDefaultLabelPosition.Right, IsDynamicOverflowEnabled = true };
    private RepositorySnapshot? snapshot;
    private readonly RepositoryChangeMonitor monitor;
    private RepositoryVersion lastRead;
    internal GitRepository Repository { get; }
    internal new string Name { get; }
    private bool commandRunning;
    private bool sidebarDirty;
    internal bool IsWorking => commandRunning || changes.IsWorking;

    internal RepositoryPage(MainWindow window, GitRepository repo)
    {
        this.window = window; Repository = repo;
        monitor = repo.WatchChanges();
        Name = new DirectoryInfo(repo.Root).Name;
        folded.UnionWith(window.Settings.Collapsed.GetValueOrDefault(repo.Root) ?? []);
        pinned.UnionWith(window.Settings.PinnedRefs.GetValueOrDefault(repo.Root) ?? []);
        browser = new(window, repo, (hash) => NavigateAsync("history", hash), PathHistoryAsync, MutateAsync);
        Background = Brush(Paper);
        BranchIndicator.ColumnDefinitions.Add(AutoCol()); BranchIndicator.ColumnDefinitions.Add(StarCol());
        Place(BranchIndicator, Icon(BranchGlyph, 16, Green)); Place(BranchIndicator, head, column: 1);
        var arrow = new Microsoft.UI.Xaml.Shapes.Polyline { Points = [new(2, 1), new(5, 4), new(2, 7)],
            Stroke = Brush(Muted), StrokeThickness = 1.4, Width = 8, Height = 8,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, CenterPoint = new(4, 4, 0) };
        arrow.Rotation = 180;
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            arrow.RotationTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
        var paneIcon = new Grid { Width = 20, Height = 16, Padding = new(2, 1, 1, 1),
            BorderBrush = Brush(Muted), BorderThickness = new(1), CornerRadius = new(2) };
        paneIcon.Children.Add(new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Background = Brush(Muted) });
        paneIcon.Children.Add(arrow);
        var toggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { IsChecked = true, Content = paneIcon, Width = 32, Height = 32,
            Padding = new(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new(0) };
        // The outlined pane already conveys the state. Keep the checked surface neutral in both themes.
        toggle.Style = (Style)Application.Current.Resources["SidebarToggleStyle"];
        head.TextLineBounds = TextLineBounds.Tight;
        Toolbar.Resources["AppBarThemeCompactHeight"] = 40d;
        void Command(AppBarButton button, string title, string glyph, Func<Task> action)
        {
            button.Label = title; button.Icon = Icon(glyph); button.Click += async (_, _) => await action();
            ToolTipService.SetToolTip(button, title);
            void Fit(DependencyObject _, DependencyProperty __) => button.MaxWidth =
                Toolbar.DefaultLabelPosition == CommandBarDefaultLabelPosition.Collapsed && !(Toolbar.IsOpen && button.IsInOverflow) ? CompactCommandWidth : double.PositiveInfinity;
            Toolbar.RegisterPropertyChangedCallback(CommandBar.DefaultLabelPositionProperty, Fit);
            Toolbar.RegisterPropertyChangedCallback(CommandBar.IsOpenProperty, Fit);
            button.RegisterPropertyChangedCallback(AppBarButton.IsInOverflowProperty, Fit);
            Toolbar.PrimaryCommands.Add(button);
        }
        Command(fetch, L.Text("获取"), "\uEBD3", FetchSelectedAsync);
        Command(pull, L.Text("拉取"), "\uE896", () => SyncAsync(false));
        Command(push, L.Text("推送"), "\uE898", () => SyncAsync(true));
        Command(branch, L.Text("新建分支"), BranchGlyph, NewBranchAsync);
        Command(stash, L.Text("储藏"), "\uE7B8", StashAsync);
        var refresh = new AppBarButton();
        Command(refresh, L.Text("刷新"), "\uE72C", RefreshSafelyAsync);
        ToolTipService.SetToolTip(fetch, L.Text("从远程下载提交并更新远程跟踪分支"));
        ToolTipService.SetToolTip(refresh, L.Text("重新读取本地仓库状态（F5）"));
        ExtraCommands(Toolbar);
        workspace.ColumnDefinitions.Add(navColumn); workspace.ColumnDefinitions.Add(StarCol());
        var side = new Grid(); side.RowDefinitions.Add(AutoRow()); side.RowDefinitions.Add(StarRow());
        Chrome.Name(refFilter,L.Text("筛选引用"));
        refFilter.TextChanged += (_, _) => { foldedSearchRemotes.Clear(); BuildSidebar(); };
        var filterRow = new Grid { ColumnSpacing = 4, Margin = new(5, 6, 8, 2) };
        filterRow.ColumnDefinitions.Add(AutoCol()); filterRow.ColumnDefinitions.Add(StarCol());
        Place(filterRow, toggle); Place(filterRow, refFilter, column: 1); Place(side, filterRow);
        var refs = new ScrollViewer { Content = links, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Place(side, refs, 1);
        var sidebar = new Border { Background = Brush(CanvasColor), BorderBrush = Brush(Line), BorderThickness = new(0, 0, 1, 0), Child=side };
        Place(workspace, sidebar); Place(workspace, panel, column: 1); Place(this, workspace);
        var divider = new PaneDivider(workspace, true, L.Text("调整仓库侧栏宽度"), () => navColumn.ActualWidth, width =>
        {
            if (!navVisible) return;
            sidebarWidth = Math.Clamp(width, 144, Math.Max(144, Math.Min(460, workspace.ActualWidth - 320)));
            navColumn.Width = new(sidebarWidth);
            window.SizeNavigation();
        });
        Place(workspace, divider);
        void UpdateSidebar()
        {
            navVisible = toggle.IsChecked == true;
            refFilter.Visibility = refs.Visibility = divider.Visibility = navVisible ? Visibility.Visible : Visibility.Collapsed;
            navColumn.Width = new(navVisible ? sidebarWidth : 46);
            arrow.Rotation = navVisible ? 180 : 0;
            string action = navVisible ? L.Text("隐藏仓库侧栏") : L.Text("显示仓库侧栏");
            Chrome.Name(toggle, action);
            ToolTipService.SetToolTip(toggle, action);
        }
        toggle.Checked += (_, _) => UpdateSidebar();
        toggle.Unchecked += (_, _) => UpdateSidebar();
        UpdateSidebar();
        history.RepositoryChanged += async (_, _) => await RefreshSafelyAsync();
        changes.RepositoryChanged += async (_, _) => await window.RunAsync(L.Text("刷新引用"), () => RefreshAsync(reloadView: view != "changes"));
        history.BrowseTreeRequested += async hash => await NavigateAsync("files", hash);
        ApplyMode(!repo.IsBare && window.Settings.SimpleRepositories.Contains(repo.Root));
    }

    private void ApplyMode(bool enabled)
    {
        IsSimple = enabled;
        workspace.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (enabled && simple == null)
        {
            simple = new SimpleModeView(window, Repository, MutateAsync, AddRemoteAsync, RefreshSafelyAsync);
            Place(this, simple);
        }
        if (simple != null) simple.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (enabled) browser.CancelPreview();
        else simple?.CancelPreview();
    }

    internal async Task ToggleModeAsync()
    {
        if (Repository.IsBare || IsWorking) return;
        ApplyMode(!IsSimple);
        if (IsSimple) window.Settings.SimpleRepositories.Add(Repository.Root);
        else window.Settings.SimpleRepositories.Remove(Repository.Root);
        window.UpdateMode();
        window.Settings.Save();
        await RefreshSafelyAsync();
    }

    internal async Task SearchAsync()
    {
        if (IsSimple) return;
        if (view == "changes") { changes.FocusDiffSearch(); return; }
        if (view != "history") await NavigateAsync("history");
        history.FocusSearch();
    }

    internal Task RefreshSafelyAsync() => IsWorking ? Task.CompletedTask : window.RunAsync(L.Text("刷新仓库"), () => RefreshAsync(), showProgress: true);
    internal void StopMonitoring() { monitor.Dispose(); browser.CancelPreview(); simple?.CancelPreview(); }
    internal async Task RefreshIfChangedAsync()
    {
        if (IsWorking) return;
        var version = monitor.Version;
        if (snapshot != null && monitor.Available && version == lastRead) return;
        bool reload = snapshot == null || !monitor.Available || version.References != lastRead.References ||
            view is "changes" or "ignored" or "tools";
        await window.RunAsync(L.Text("读取仓库变化"), () => RefreshAsync(reload), showProgress: snapshot == null);
    }
    private async Task RefreshAsync(bool reloadView = true)
    {
        var version = monitor.Version;
        int id = ++refreshId;
        var stateTask = Repository.SnapshotAsync();
        var treesTask = Repository.WorktreesAsync();
        var parentTask = Repository.SuperprojectAsync();
        var modulesTask = Repository.SubmoduleLinksAsync();
        await Task.WhenAll(stateTask, treesTask, parentTask, modulesTask);
        var state = stateTask.Result;
        if (id != refreshId) return;
        bool sidebarChanged = snapshot == null || snapshot.Branch != state.Branch || snapshot.HasHead != state.HasHead ||
            snapshot.Changes.Count != state.Changes.Count || !snapshot.Branches.SequenceEqual(state.Branches) ||
            !snapshot.Tags.SequenceEqual(state.Tags) || !snapshot.Remotes.SequenceEqual(state.Remotes) ||
            !snapshot.Stashes.SequenceEqual(state.Stashes) || !worktrees.SequenceEqual(treesTask.Result) ||
            !submodules.SequenceEqual(modulesTask.Result) || superproject != parentTask.Result;
        snapshot = state; worktrees = treesTask.Result;
        superproject = parentTask.Result; submodules = modulesTask.Result;
        if (revision is not null && (revision.StartsWith("refs/heads/") && !state.Branches.Any(b => !b.Remote && "refs/heads/" + b.Name == revision)
                || revision.StartsWith("refs/tags/") && !state.Tags.Any(t => "refs/tags/" + t == revision)
                || revision.StartsWith("refs/remotes/") && !state.Branches.Any(b => b.Remote && "refs/remotes/" + b.Name == revision)
                || revision.StartsWith("stash@{") && !state.Stashes.Any(s => s.Name == revision)))
            revision = null;
        head.Text = state.Detached ? "HEAD · " + state.Branch : state.Branch;
        if (head.Text.Length > 30) head.Text = head.Text[..27] + "…";
        ToolTipService.SetToolTip(head, state.Branch);
        var activeBranch = state.Branches.FirstOrDefault(b => b.Current);
        pull.Label = activeBranch?.Behind > 0 ? L.Format($"拉取 ↓{activeBranch.Behind}") : L.Text("拉取");
        push.Label = activeBranch?.Ahead > 0 ? L.Format($"推送 ↑{activeBranch.Ahead}") : L.Text("推送");
        if (activeBranch?.UpstreamGone == true) head.Text += " ⚠";
        fetch.IsEnabled = state.Remotes.Count > 0;
        push.IsEnabled = fetch.IsEnabled && !state.Detached && state.HasHead;
        pull.IsEnabled = push.IsEnabled && !Repository.IsBare;
        branch.IsEnabled = state.HasHead; stash.IsEnabled = state.HasHead && state.Changes.Count > 0;
        sidebarDirty |= sidebarChanged;
        if (IsSimple) await simple!.LoadAsync(state);
        else
        {
            if (sidebarDirty) { BuildSidebar(); sidebarDirty = false; }
            if (reloadView) await LoadViewAsync();
        }
        if (id == refreshId) lastRead = version;
    }
    private Task NavigateAsync(string target, string? reference = null) => window.RunAsync(L.Text("加载视图"), async () =>
    {
        view = target; revision = reference; UpdateSidebarSelection(); await LoadViewAsync();
    }, showProgress: true);
    private async Task LoadViewAsync()
    {
        if (view != "files") browser.CancelPreview();
        if (view == "changes")
        {
            panel.Content = changes;
            if (boundChanges) await changes.RefreshAsync();
            else { await changes.SetRepositoryAsync(Repository); boundChanges = true; }
        }
        else if (view == "history")
        {
            panel.Content = history; await history.LoadAsync(Repository, revision);
        }
        else
        {
            panel.Content = browser; await browser.LoadAsync(view, revision);
        }
    }

    private void UpdateSidebarSelection()
    {
        var next = (view, view == "history" ? revision : null);
        if (selectedLink == next) return;
        if (selectedLink is { } prior && sidebarSelections.TryGetValue(prior, out var clear)) clear(false);
        if (sidebarSelections.TryGetValue(next, out var select)) select(true);
        selectedLink = next;
    }

    private void BuildSidebar()
    {
        if (snapshot is not { } state) return;
        links.Children.Clear();
        sidebarSelections.Clear();
        selectedLink = null;
        bool Matches(string value) => value.Contains(refFilter.Text.Trim(),StringComparison.OrdinalIgnoreCase);
        static TextBlock SidebarLabel(string text, double size, string color, bool bold = false)
        {
            var label = Label(text, size, color, bold);
            label.TextLineBounds = TextLineBounds.Tight;
            return label;
        }
        static IconElement SidebarIcon(string glyph, double size)
        {
            var icon = Icon(glyph, size);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            return icon;
        }
        void Add(string title, string glyph, Func<Task> action, (string View, string? Reference)? destination = null, string? hint = null,
            string? badge = null, MenuFlyout? menu = null, StackPanel? parentList = null, bool? expanded = null,
            string? accessibleName = null)
        {
            var list = parentList ?? links;
            var row = new Grid { ColumnSpacing = expanded.HasValue ? 5 : 9, VerticalAlignment = VerticalAlignment.Center };
            int iconColumn = 0;
            if (expanded is bool open)
            {
                row.ColumnDefinitions.Add(AutoCol());
                Place(row, SidebarIcon(open ? "\uE70D" : "\uE76C", 9));
                iconColumn++;
            }
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(AutoCol());
            var icon = SidebarIcon(glyph, 14);
            var label = SidebarLabel(title, 13, Ink, expanded.HasValue);
            Place(row, icon, column: iconColumn); Place(row, label, column: iconColumn + 1);
            if (!string.IsNullOrEmpty(badge)) Place(row, SidebarLabel(badge, 11, Muted, true), column: iconColumn + 2);
            var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center, Background = Brush(CanvasColor), BorderThickness = new(0), CornerRadius = new(6), Padding = new(10, 6, 10, 6) };
            if (destination is { } key)
                sidebarSelections[key] = selected =>
                {
                    icon.Foreground = Brush(selected ? Green : Muted);
                    label.Foreground = Brush(selected ? Green : Ink);
                    label.FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                    button.Background = Brush(selected ? Tint : CanvasColor);
                };
            Chrome.Name(button, accessibleName ?? title); ToolTipService.SetToolTip(button, hint ?? title); button.Click += async (_, _) => await action();
            if (menu is not null)
            {
                button.ContextFlyout = menu;
                var holder = new Grid();
                holder.ColumnDefinitions.Add(StarCol()); holder.ColumnDefinitions.Add(AutoCol());
                var more = IconButton(L.Format($"{accessibleName ?? title}操作"), "\uE712", (_, _) => { });
                more.Width = 25; more.Height = 26; more.Flyout = menu;
                Place(holder, button); Place(holder, more, column: 1); list.Children.Add(holder);
            }
            else list.Children.Add(button);
        }
        bool Section(string name, int? count = null)
        {
            var button = new Button { BorderThickness = new(0), Background = Brush(CanvasColor), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center, Padding = new(7, 5, 8, 5), Margin = new(0, 6, 0, 0) };
            var row = Row(7);
            var chevron = SidebarIcon(folded.Contains(name) ? "\uE76C" : "\uE70D", 9);
            chevron.Margin = new(0, 0, 0, 2);
            row.Children.Add(chevron);
            row.Children.Add(SidebarLabel(L.Text(name), 12, Muted, true)); if (count.HasValue) row.Children.Add(SidebarLabel(count.ToString()!, 11, Muted));
            button.Content = row; button.Click += (_, _) => { if (!folded.Remove(name)) folded.Add(name); SaveSidebar(); BuildSidebar(); };
            Chrome.Name(button, L.Text(name));
            links.Children.Add(button); return refFilter.Text.Trim().Length > 0 || !folded.Contains(name);
        }
        MenuFlyout PathMenu(string path)
        {
            var menu = new MenuFlyout();
            menu.Items.Add(Item(L.Text("复制路径"), () =>
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage(); data.SetText(path);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); return Task.CompletedTask;
            }));
            return menu;
        }
        if (superproject is { } parent) Add(L.Text("打开父仓库"), "\uE74A", () => window.OpenAsync(parent), hint: parent, menu: PathMenu(parent));
        if (Section("工作树",worktrees.Count))
        {
            foreach (var tree in worktrees.Where(t => !t.Current && !t.Bare && !t.Prunable && Matches(t.Path)))
                Add(tree.Branch ?? Path.GetFileName(tree.Path), BranchGlyph, () => window.OpenAsync(tree.Path), hint: tree.Path, menu: PathMenu(tree.Path));
            Add(L.Text("管理工作树"), "\uE8B7", WorktreesAsync);
        }
        if (pinned.Count > 0 && Section("已固定"))
            foreach (var b in state.Branches.Where(b => pinned.Contains(FullRef(b)) && Matches(b.Name)))
                Add(b.Name, "\uE718", () => NavigateAsync("history", FullRef(b)), menu: BranchMenu(b));
        if (submodules.Count > 0 && Section("子模块", submodules.Count))
            foreach (var module in submodules.Where(m => Matches(m.Name)))
                Add(module.Name, "\uE8F1", () => module.Initialized ? window.OpenAsync(module.Path) : ShowToolAsync("子模块"),
                    hint: module.Path, badge: module.Initialized ? null : L.Text("待初始化"), menu: PathMenu(module.Path));
        if (Section("工作区"))
        {
            void Page(string title, string glyph, string target, string? badge = null) =>
                Add(L.Text(title), glyph, () => NavigateAsync(target), (target, null), badge: badge);
            Page("提交历史", "\uE81C", "history");
            if (!Repository.IsBare) Page("本地更改", "\uE70F", "changes", state.Changes.Count.ToString());
            Page("文件树", "\uE8B7", "files");
            Page("引用日志", "\uE823", "reflog");
            Page("仓库概览", "\uE9F9", "summary");
            Page("子模块与扩展", "\uE912", "tools");
            Page("拉取请求", BranchGlyph, "requests");
        }
        var local = state.Branches.Where(b => !b.Remote).ToList();
        if (Section("本地分支", local.Count))
        {
            foreach (var b in local.Where(b => Matches(b.Name)))
            {
                string r = "refs/heads/" + b.Name;
                Add(b.Name, BranchGlyph, () => NavigateAsync("history", r), ("history", r),
                    hint: b.UpstreamGone ? L.Text("上游引用已消失") : b.Upstream, badge: b.UpstreamGone ? "⚠" : b.Current ? "HEAD" : worktrees.Any(t => !t.Current && t.Branch == b.Name) ? L.Text("工作树") : null, menu: BranchMenu(b));
            }
        }
        if (Section("远程", state.Remotes.Count))
        {
            bool filtering = !string.IsNullOrWhiteSpace(refFilter.Text);
            var remoteFolds = filtering ? foldedSearchRemotes : folded;
            var byLength = state.Remotes.OrderByDescending(r => r.Length).ToArray();
            var remoteBranches = state.Branches.Where(b => b.Remote && Matches(b.Name))
                .ToLookup(b => byLength.FirstOrDefault(r => b.Name.StartsWith(r + "/", StringComparison.Ordinal)));
            foreach (var remote in state.Remotes)
            {
                var branches = remoteBranches[remote];
                if (filtering && !Matches(remote) && !branches.Any()) continue;
                string foldKey = "remote/" + remote;
                bool expanded = !remoteFolds.Contains(foldKey);
                var menu = new MenuFlyout();
                menu.Items.Add(Item(L.Text("获取 ") + remote, () => MutateAsync(L.Text("获取"), () => window.NetworkAsync(L.Text("获取"), token => Repository.FetchAsync(remote, token)))));
                menu.Items.Add(Item(L.Text("修改远程地址…"), () => EditRemoteAsync(remote)));
                AddGraphVisibilityItem(menu, "refs/remotes/" + remote + "/");
                menu.Items.Add(Item(L.Text("移除远程"), () => ConfirmWriteAsync(L.Text("移除远程"), remote, () => Repository.RemoveRemoteAsync(remote))));
                Add(remote, "\uE774", () =>
                {
                    if (!remoteFolds.Remove(foldKey)) remoteFolds.Add(foldKey);
                    if (!filtering) SaveSidebar();
                    BuildSidebar();
                    return Task.CompletedTask;
                }, menu: menu, expanded: expanded);
                if (!expanded || !branches.Any()) continue;
                var children = new StackPanel { Spacing = 1 };
                links.Children.Add(new Border { Child = children, BorderBrush = Brush(Line), BorderThickness = new(1, 0, 0, 0),
                    Margin = new(25, 0, 0, 3), Padding = new(6, 0, 0, 0) });
                foreach (var b in branches)
                {
                    string r = "refs/remotes/" + b.Name;
                    Add(b.Name[(remote.Length + 1)..], BranchGlyph, () => NavigateAsync("history", r), ("history", r), b.Name,
                        menu: BranchMenu(b), parentList: children, accessibleName: b.Name);
                }
            }
            Add(L.Text("添加远程…"), "\uE710", AddRemoteAsync);
        }
        if (Section("标签", state.Tags.Count))
        {
            foreach (var tag in state.Tags.Where(Matches))
            {
                var menu = new MenuFlyout(); var r = "refs/tags/" + tag;
                AddGraphVisibilityItem(menu, r);
                menu.Items.Add(Item(L.Text("与 HEAD 比较…"), () => CompareAsync(r)));
                if (!Repository.IsBare) menu.Items.Add(Item(L.Text("检出此版本"), () => ConfirmWriteAsync(L.Text("检出此版本"), tag + L.Text("（分离 HEAD）"), () => Repository.CheckoutAsync(r))));
                menu.Items.Add(Item(L.Text("删除标签"), () => ConfirmWriteAsync(L.Text("删除标签"), tag, () => Repository.DeleteTagAsync(tag))));
                Add(tag, "\uE8EC", () => NavigateAsync("history", r), ("history", r), menu: menu);
            }
            if (state.HasHead) Add(L.Text("新建标签…"), "\uE710", NewTagAsync);
        }
        if (Section("储藏", state.Stashes.Count))
            foreach (var stashEntry in state.Stashes.Where(s => Matches(s.Name) || Matches(s.Message)))
            {
                var menu = new MenuFlyout();
                menu.Items.Add(Item(L.Text("保存为补丁…"), () => window.RunAsync(L.Text("导出储藏补丁"), async () =>
                    await ChangesPatchDialog.SaveAsync(XamlRoot, await Repository.ExportStashPatchAsync(stashEntry.Name), "stash.patch"))));
                if (!Repository.IsBare)
                {
                    menu.Items.Add(Item(L.Text("应用"), () => MutateAsync(L.Text("应用储藏"), () => Repository.ApplyStashAsync(stashEntry.Name))));
                    menu.Items.Add(Item(L.Text("应用并弹出"), () => ConfirmWriteAsync(L.Text("应用并弹出"), stashEntry.Message, () => Repository.ApplyStashAsync(stashEntry.Name, true))));
                }
                menu.Items.Add(Item(L.Text("删除储藏"), () => ConfirmWriteAsync(L.Text("删除储藏"), stashEntry.Message, () => Repository.DropStashAsync(stashEntry.Name))));
                Add(stashEntry.Message, "\uE7B8", () => NavigateAsync("history", stashEntry.Name), ("history", stashEntry.Name), stashEntry.Name + " " + stashEntry.Message, menu: menu);
            }
        UpdateSidebarSelection();
    }
    private static string FullRef(GitBranch b) => (b.Remote ? "refs/remotes/" : "refs/heads/") + b.Name;
    private void SaveSidebar()
    {
        window.Settings.Collapsed[Repository.Root] = folded.ToArray();
        window.Settings.PinnedRefs[Repository.Root] = pinned.ToArray();
        window.Settings.Save();
    }
}
