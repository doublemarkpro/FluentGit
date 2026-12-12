using FluentGit.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow : Window
{
    private readonly Grid frame = new() { Background = Brush(CanvasColor) };
    private readonly Grid navigation = new() { MinHeight = 42, BorderBrush = Brush(Line), BorderThickness = new(0, 1, 0, 1) };
    private readonly Grid destinations = new() { Padding = new(6, 2, 6, 2), ColumnSpacing = 2,
        BorderBrush = Brush(Line), BorderThickness = new(0, 0, 1, 0) };
    private readonly ColumnDefinition brandColumn = new(), destinationColumn = new();
    private readonly Grid tabs = new();
    private readonly Border branchHost = new() { BorderBrush = Brush(Line), BorderThickness = new(1, 0, 0, 0),
        Padding = new(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border commandHost = new();
    private readonly Button modeButton = new() { Margin = new(4, 0, 8, 0), Padding = new(8, 4, 8, 4), BorderThickness = new(0) };
    private readonly StackPanel tabList = Row(5);
    private readonly ScrollViewer tabScroll = new();
    private readonly Button scrollTabsLeft, scrollTabsRight, openTab;
    private readonly Grid workspaceHost = new(), zoomHost = new();
    private readonly Grid pages = new();
    private FrameworkElement? homePage;
    private DevelopmentActivityPage? activityPage;
    private readonly MenuBar menuBar = new();
    internal ClientSettings Settings { get; private set; } = ClientSettings.Load();
    private readonly Stack<string> closedTabs = new();
    private readonly ContentControl page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock status = Label(L.Text("就绪"), 12, Muted);
    private readonly TextBlock pathLabel = Label("", 12, Muted);
    private readonly RecentRepositories recent = new();
    private readonly List<RepositoryPage> sessions = [];
    private readonly ProgressBar progress = new() { Height = 2, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer progressDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private int pendingOperations;
    private readonly InfoBar message = new() { IsOpen = false, IsClosable = true, Margin = new(10, 0, 10, 0) };
    private readonly Button cancelNetwork = new() { Visibility = Visibility.Collapsed, Padding = new(8, 1, 8, 1), FontSize = 12 };
    private readonly List<(string Label, CancellationTokenSource Source)> networkRequests = [];
    private RepositoryPage? current;
    private string? lastRepositoryRoot;
    private int busyCount;
    private bool windowWasInactive;
    private readonly Windows.UI.ViewManagement.UISettings systemColors = new();
    private Windows.UI.Color SystemAccent => systemColors.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
    private void SystemColorsChanged(Windows.UI.ViewManagement.UISettings _, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (Settings.AccentColor == "system") ApplyPalette(); });

    internal MainWindow(string? initialPath, string[]? restoredTabs = null, int activeTab = -1)
    {
        Title = "FluentGit";
        CodeTypeface.Apply(Settings);
        Application.Current.Resources["HistoryCodeTypeface"] = CodeTypeface.History;
        GitDiagnostics.Enabled = Settings.TraceGit;
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var area = display.WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min(area.Width, 1380), Math.Min(area.Height, 900)));
        ApplicationIcon.Attach(this);
        for (int i = 0; i < 5; i++) frame.RowDefinitions.Add(i == 3 ? StarRow() : AutoRow());
        var titleRow = new Grid { MinHeight = 42, Background = Brush(CanvasColor) };
        titleRow.ColumnDefinitions.Add(brandColumn); titleRow.ColumnDefinitions.Add(AutoCol()); titleRow.ColumnDefinitions.Add(StarCol());
        var brand = Row(9);
        brand.Margin = new(16, 0, 0, 0);
        brand.Children.Add(BrandMark(23));
        brand.Children.Add(Label("FluentGit", 16, Ink, true));
        titleRow.Children.Add(brand);
        Place(titleRow, menuBar, column: 1);
        var dragArea = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) }; Place(titleRow, dragArea, column: 2);
        Place(frame, titleRow);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(dragArea);
            AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.ButtonForegroundColor = Color(Ink);
        }
        navigation.ColumnDefinitions.Add(destinationColumn);
        navigation.ColumnDefinitions.Add(AutoCol());
        navigation.ColumnDefinitions.Add(AutoCol());
        navigation.ColumnDefinitions.Add(StarCol());
        navigation.ColumnDefinitions.Add(AutoCol());
        modeButton.Click += async (_, _) =>
        {
            if (current is { } session) await RunAsync(L.Text("切换模式"), session.ToggleModeAsync);
        };
        modeButton.SizeChanged += (_, _) => SizeNavigation();
        Place(navigation, modeButton, column: 4);
        destinations.ColumnDefinitions.Add(StarCol()); destinations.ColumnDefinitions.Add(StarCol());
        Place(navigation, destinations);
        Place(navigation, branchHost, column: 2); Place(navigation, commandHost, column: 3);
        Place(frame, navigation, 1);
        navigation.SizeChanged += (_, _) => SizeNavigation();
        branchHost.SizeChanged += (_, _) => SizeNavigation();
        scrollTabsLeft = IconButton(L.Text("向左滚动仓库标签"), "\uE76B", (_, _) => ScrollTabs(-1));
        scrollTabsRight = IconButton(L.Text("向右滚动仓库标签"), "\uE76C", (_, _) => ScrollTabs(1));
        openTab = IconButton(L.Text("打开仓库 (Ctrl+O)"), "\uE710", async (_, _) => await OpenFolderAsync());
        ConfigureTabStrip();
        ConfigureActivityRepositoryDrop(navigation);
        ConfigureActivityRepositoryDrop(tabs);
        progress.VerticalAlignment = VerticalAlignment.Bottom;
        progress.IsHitTestVisible = false;
        Place(frame, progress, 1);
        progressDelay.Tick += (_, _) =>
        {
            progressDelay.Stop();
            if (pendingOperations > 0) { progress.Visibility = Visibility.Visible; progress.IsIndeterminate = true; }
        };
        Place(frame, message, 2);
        workspaceHost.ColumnDefinitions.Add(AutoCol()); workspaceHost.ColumnDefinitions.Add(StarCol());
        page.Content = pages;
        var zoomBox = new Viewbox { Stretch = Stretch.Uniform, Child = page };
        zoomHost.Children.Add(zoomBox); zoomHost.SizeChanged += (_, _) => UpdateZoom();
        Place(workspaceHost, zoomHost, column: 1); Place(frame, workspaceHost, 3);
        var footer = new Grid { Padding = new(17, 4, 17, 5), ColumnSpacing = 14, BorderBrush = Brush(Line), BorderThickness = new(0, 1, 0, 0) };
        footer.ColumnDefinitions.Add(AutoCol()); footer.ColumnDefinitions.Add(StarCol());
        var live = Row(7);
        live.Children.Add(new Border { Height = 7, Width = 7, Background = Brush(Green), CornerRadius = new(4) });
        live.Children.Add(status);
        cancelNetwork.Click += (_, _) => { if (networkRequests.LastOrDefault().Source is { } source) source.Cancel(); };
        live.Children.Add(cancelNetwork);
        var activity = IconButton(L.Text("操作记录"), "\uE9D9", async (_, _) => await ActivityAsync()); activity.Height = 22; live.Children.Add(activity);
        pathLabel.HorizontalAlignment = HorizontalAlignment.Right;
        Place(footer, live); Place(footer, pathLabel, column: 1);
        Place(frame, footer, 4);
        Content = frame;
        BuildMenus(); ApplyAppearance(); DockTabs(); UpdateNotificationPolling();
        frame.ActualThemeChanged += (_, _) => ApplyPalette();
        systemColors.ColorValuesChanged += SystemColorsChanged;
        SetKeys();
        if (restoredTabs == null && string.IsNullOrWhiteSpace(initialPath)) ShowHome();
        frame.Loaded += async (_, _) =>
        {
            if (sessionReady) return;
            sessionReady = true;
            if (restoredTabs is not null)
                await RestoreSessionsAsync(restoredTabs, activeTab);
            else if (!string.IsNullOrWhiteSpace(initialPath)) await OpenAsync(initialPath);
            else await RunAsync(L.Text("恢复会话"), RestoreInterruptedAsync);
            if (stopped) return;
            if (current == null && homePage == null)
            {
                bool wasOpen = message.IsOpen;
                ShowHome();
                message.IsOpen = wasOpen;
            }
            Checkpoint();
            StartScheduledFetch();
        };
        Activated += async (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) { windowWasInactive = true; return; }
            if (!windowWasInactive) return;
            windowWasInactive = false;
            if (current != null && busyCount == 0 && frame.XamlRoot != null && !DialogIsOpen())
                await current.RefreshIfChangedAsync();
        };
        Closed += (_, _) => { EndSession(); activityPage?.Deactivate(); systemColors.ColorValuesChanged -= SystemColorsChanged; progressDelay.Stop(); foreach (var s in sessions) s.StopMonitoring(); };
    }

    private void SetKeys()
    {
        frame.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        frame.KeyboardAccelerators.Clear();
        if (ShortcutError(Settings.Shortcuts) != null) Settings.Shortcuts.Clear();
        var openHint = L.Text("打开仓库 (Ctrl+O)").Replace("Ctrl+O", Settings.Shortcuts.GetValueOrDefault("Ctrl+O", "Ctrl+O"));
        Chrome.Name(openTab, openHint);
        ToolTipService.SetToolTip(openTab, openHint);
        foreach (var session in sessions) session.UpdateShortcutHints();
        foreach (var (item, cmd) in menuItems.Where(c => c.Cmd.Key != VirtualKey.None))
        {
            var binding = Shortcut(cmd);
            item.KeyboardAcceleratorTextOverride = binding.Text;
            var key = new KeyboardAccelerator { Key = binding.Key, Modifiers = binding.Modifiers };
            key.Invoked += async (_, e) =>
            {
                if (!Available(cmd) || DialogIsOpen()) return;
                if (cmd.Key == VirtualKey.V && TextInputFocused()) return;
                e.Handled = true; await RunAsync(cmd.Text, cmd.Execute);
            };
            frame.KeyboardAccelerators.Add(key);
        }
    }

    private void ShowHome()
    {
        activityPage?.Deactivate();
        if (current is not null) current.Visibility = Visibility.Collapsed;
        current = null; Title = "FluentGit"; message.IsOpen = false; pathLabel.Text = ""; status.Text = L.Text("就绪");
        if (homePage != null) pages.Children.Remove(homePage);
        homePage = Home(); pages.Children.Add(homePage); DrawTabs();
    }

    private void DrawTabs()
    {
        if (Settings.PinnedTabs.Count != 0)
        {
            var ordered = sessions.OrderByDescending(IsPinned).ToArray();
            sessions.Clear();
            sessions.AddRange(ordered);
        }
        Checkpoint();
        tabList.Children.Clear();
        destinations.Children.Clear();
        branchHost.Child = current?.BranchIndicator;
        branchHost.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        void AddTab(string name, string glyph, bool selected, Action choose, RepositoryPage? session = null, string? shortName = null)
        {
            var group = new Grid { MinHeight = 32 };
            group.ColumnDefinitions.Add(StarCol()); group.ColumnDefinitions.Add(AutoCol());
            var content = new Grid { ColumnSpacing = 7, VerticalAlignment = VerticalAlignment.Center };
            content.ColumnDefinitions.Add(AutoCol()); content.ColumnDefinitions.Add(StarCol());
            bool pinned = session != null && IsPinned(session);
            var icon = Icon(pinned ? "\uE718" : glyph, 15, selected ? Green : Muted);
            if (session != null && Settings.TabColors.TryGetValue(session.Repository.Root, out var color)
                && TabPalette.Any(p => p.Color == color))
                icon.Foreground = new SolidColorBrush(Chrome.Color(color));
            icon.VerticalAlignment = VerticalAlignment.Center;
            Place(content, icon);
            var label = Label(name, 13, selected ? Green : Ink, selected);
            label.TextLineBounds = TextLineBounds.Tight;
            label.VerticalAlignment = VerticalAlignment.Center;
            Place(content, label, column: 1);
            var button = new Button { Content = content, Padding = new(9, 5, 9, 5), HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Chrome.Name(button, name);
            button.BorderThickness = new(0); button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.MaxWidth = 220;
            if (session is not null)
            {
                if (pinned) Chrome.Name(button, L.Text("已固定") + " · " + name);
                ToolTipService.SetToolTip(button, session.Repository.Root);
                AttachTabMenu(button, session);
            }
            group.Children.Add(button);
            if (session is not null && !pinned)
                Place(group, IconButton(L.Text("关闭 ") + name, "\uE711", (_, _) => { if (!session.IsWorking) Close(session); }), column: 1);
            var tab = new Border { Child = group, Background = Brush(selected ? Tint : CanvasColor),
                VerticalAlignment = VerticalAlignment.Center, CornerRadius = new(6),
                BorderBrush = Brush(selected ? Line : CanvasColor), BorderThickness = new(1) };
            if (session is null)
            {
                button.Click += (_, _) => choose();
                ToolTipService.SetToolTip(button, name);
                button.Padding = new(4);
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                Place(destinations, tab, column: destinations.Children.Count);
                // Preserve both shortcuts when the sidebar is narrow or interface text is large.
                group.SizeChanged += (_, e) =>
                {
                    label.Visibility = Visibility.Visible;
                    label.Text = name;
                    label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (e.NewSize.Width >= label.DesiredSize.Width + 32) return;
                    label.Text = shortName ?? name;
                    label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (e.NewSize.Width < label.DesiredSize.Width + 32) label.Visibility = Visibility.Collapsed;
                };
            }
            else
            {
                if (!Settings.VerticalTabs) tab.Margin = new(TabSideMargin, 0, TabSideMargin, 0);
                AttachTabDrag(tab, button, session, choose);
                tabList.Children.Add(tab);
                if (selected) tab.Loaded += (_, _) => RevealCurrentTab();
            }
        }
        bool activitySelected = activityPage?.Visibility == Visibility.Visible;
        AddTab(L.Text("仓库中心"), "\uE80F", current is null && !activitySelected, ShowHome, shortName: L.Text("首页"));
        AddTab(L.Text("提交统计"), "\uE787", activitySelected, () => _ = ShowDevelopmentActivityAsync(), shortName: L.Text("统计"));
        foreach (var session in sessions)
            AddTab(TabName(session), "\uE8B7", current == session, () => _ = ActivateAsync(session), session);
        UpdateMode();
    }
    internal void UpdateMode()
    {
        bool simple = current?.IsSimple == true;
        commandHost.Child = simple ? null : current?.Toolbar;
        modeButton.Visibility = current is { Repository.IsBare: false } ? Visibility.Visible : Visibility.Collapsed;
        modeButton.Content = ActionContent(L.Text("简易模式"), "\uE8BE", simple ? Green : Ink, simple);
        modeButton.VerticalContentAlignment = VerticalAlignment.Center;
        modeButton.MinHeight = 32;
        modeButton.Background = Brush(simple ? Tint : CanvasColor);
        string action = simple ? L.Text("切换到专业模式") : L.Text("切换到简易模式");
        Chrome.Name(modeButton, action);
        ToolTipService.SetToolTip(modeButton, action);
        SizeNavigation();
        UpdateMenus();
    }
    private void Close(RepositoryPage session)
    {
        int index = sessions.IndexOf(session);
        sessions.Remove(session);
        session.StopMonitoring();
        pages.Children.Remove(session);
        closedTabs.Push(session.Repository.Root);
        if (current == session)
        {
            if (sessions.Count == 0) ShowHome();
            else _ = ActivateAsync(sessions[Math.Min(index, sessions.Count - 1)]);
        }
        else DrawTabs();
    }

    private async Task ActivateAsync(RepositoryPage session)
    {
        activityPage?.Deactivate();
        if (current == session) { await session.RefreshIfChangedAsync(); return; }
        if (current != null) current.Visibility = Visibility.Collapsed;
        if (homePage != null) homePage.Visibility = Visibility.Collapsed;
        current = session;
        lastRepositoryRoot = session.Repository.Root;
        session.Visibility = Visibility.Visible;
        pathLabel.Text = session.Repository.Root;
        Title = session.Name + " · FluentGit"; status.Text = L.Text("就绪"); message.IsOpen = false;
        DrawTabs(); await session.RefreshIfChangedAsync();
    }
    private async Task OpenRepositoryAsync(string path) => await OpenRepositoryAsync(await GitRepository.OpenAsync(path));
    internal Task OpenAsync(string path) => RunAsync(L.Text("打开仓库"), () => OpenRepositoryAsync(path));
    private Task ShowDevelopmentActivityAsync() => RunAsync(L.Text("提交统计"), async () =>
    {
        if (current != null) current.Visibility = Visibility.Collapsed;
        if (homePage != null) homePage.Visibility = Visibility.Collapsed;
        current = null;
        if (activityPage == null) { activityPage = new(this); pages.Children.Add(activityPage); }
        activityPage.Visibility = Visibility.Visible;
        Title = L.Text("提交统计") + " · FluentGit";
        pathLabel.Text = ""; message.IsOpen = false;
        DrawTabs();
        await activityPage.ActivateAsync(sessions.Select(s => s.Repository.Root), recent.Paths);
    });
    internal Task OpenActivityCommitAsync(ActivityCommit commit) => RunAsync(L.Text("定位提交"), async () =>
    {
        await OpenRepositoryAsync(commit.Root);
        if (current is { } session && string.Equals(session.Repository.Root, commit.Root, StringComparison.OrdinalIgnoreCase))
            await session.ShowCommitAsync(commit.Hash);
    });
    private async Task OpenRepositoryAsync(GitRepository repository)
    {
        var session = sessions.Find(r => string.Equals(r.Repository.Root, repository.Root, StringComparison.OrdinalIgnoreCase));
        if (session is null)
        {
            session = new RepositoryPage(this, repository);
            sessions.Add(session);
            pages.Children.Add(session);
        }
        recent.Visit(repository.Root);
        await ActivateAsync(session);
    }
    private void BeginProgress() { if (++pendingOperations == 1) progressDelay.Start(); }
    private void EndProgress()
    {
        if (--pendingOperations > 0) return;
        progressDelay.Stop(); progress.IsIndeterminate = false; progress.Visibility = Visibility.Collapsed;
    }
    internal async Task RunAsync(string label, Func<Task> work, bool showProgress = false)
    {
        // A menu with an ellipsis may forward to the same command used by a toolbar.
        // Keep one task, with its cancellation source attached to the outer entry.
        if (operationScope.Value is { Finished: null } parent && parent.Label == label + "…")
        {
            if (showProgress) BeginProgress();
            try { await work(); }
            finally { if (showProgress) EndProgress(); }
            return;
        }
        var operation = StartActivity(label);
        if (current is { } owner && (label == L.Text("获取") || label == L.Text("刷新仓库")))
        {
            var root = owner.Repository.Root;
            operation.Retry = async () =>
            {
                await OpenAsync(root);
                if (current?.Repository.Root != root) return;
                if (label == L.Text("获取")) await current.FetchSelectedAsync();
                else await current.RefreshSafelyAsync();
            };
        }
        var prior = operationScope.Value;
        operationScope.Value = operation;
        busyCount++;
        if (showProgress || message.IsOpen && message.Title == L.Format($"{label}失败")) message.IsOpen = false;
        if (showProgress) { BeginProgress(); status.Text = label; }
        try { await work(); operation.Result = L.Text("完成"); status.Text = L.Text("就绪"); }
        catch (OperationCanceledException) { operation.Result = L.Text("已取消"); status.Text = L.Format($"已取消{label}"); }
        catch (Exception ex)
        {
            status.Text = L.Format($"{label}失败"); message.Title = status.Text;
            message.Message = string.IsNullOrWhiteSpace(ex.Message) ? $"{ex.GetType().Name} (0x{ex.HResult:X8})" : ex.Message;
            message.Severity = InfoBarSeverity.Error; message.IsOpen = true;
            operation.Result = L.Text("失败"); operation.Detail = message.Message;
        }
        finally { operationScope.Value = prior; operation.Finished = DateTimeOffset.Now; busyCount--; if (showProgress) EndProgress(); }
    }

    internal async Task NetworkAsync(string label, Func<CancellationToken, Task> work)
    {
        using var source = new CancellationTokenSource();
        var activity = operationScope.Value;
        if (activity != null) activity.Cancellation = source;
        networkRequests.Add((label, source));
        cancelNetwork.Content = L.Format($"取消{label}");
        cancelNetwork.Visibility = Visibility.Visible;
        BeginProgress();
        try { await work(source.Token); }
        finally
        {
            EndProgress();
            networkRequests.Remove((label, source));
            if (activity != null) activity.Cancellation = null;
            if (networkRequests.Count == 0) cancelNetwork.Visibility = Visibility.Collapsed;
            else cancelNetwork.Content = L.Format($"取消{networkRequests[^1].Label}");
        }
    }

    internal async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker(AppWindow.Id) { SettingsIdentifier = "local-repository" };
        return (await picker.PickSingleFolderAsync())?.Path;
    }
    private async Task OpenFolderAsync() => await RunAsync(L.Text("选择仓库"), async () =>
    {
        if (await PickFolderAsync() is string folder) await OpenRepositoryAsync(folder);
    });
    private async Task OpenPathAsync() => await RunAsync(L.Text("打开仓库"), async () =>
    {
        if (await PromptAsync(L.Text("打开仓库"), L.Text("本地目录"), L.Text("打开"), current?.Repository.Root ?? "") is string path)
            await OpenRepositoryAsync(path);
    });
    internal async Task<bool> DialogAsync(string title, object content, string action)
    {
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, Title = title, Content = content,
            PrimaryButtonText = action, CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close, RequestedTheme = frame.ActualTheme };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    internal async Task<string?> PromptAsync(string title, string label, string action, string initial = "")
    {
        var input = new TextBox { Header = label, Text = initial, MinWidth = 330 };
        if (!await DialogAsync(title, input, action)) return null;
        if (string.IsNullOrWhiteSpace(input.Text)) throw new ArgumentException(L.Format($"请输入{label}。"));
        return input.Text.Trim();
    }

    private async Task CreateAsync(bool clone) => await RunAsync(clone ? L.Text("克隆仓库") : L.Text("新建仓库"), async () =>
    {
        var fields = new StackPanel { Spacing = 12, MinWidth = 370 };
        var url = new TextBox { Header = L.Text("远程地址或本地源仓库"), PlaceholderText = "https://…" };
        if (clone) fields.Children.Add(url);
        var path = new TextBox { Header = L.Text("目标目录"), PlaceholderText = @"D:\Projects\my-project" };
        var ignore = new ComboBox { Header = L.Text(".gitignore 模板"), ItemsSource = GitRepository.IgnoreTemplates, SelectedIndex = 0 };
        var browse = Button(L.Text("选择目录"), "\uE8E5", async (_, _) =>
        {
            try { if (await PickFolderAsync() is string folder) path.Text = folder; }
            catch (Exception e) { path.PlaceholderText = e.Message; }
        });
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Content = fields,
            Title = clone ? L.Text("克隆仓库") : L.Text("新建 Git 仓库"), CloseButtonText = L.Text("取消"),
            PrimaryButtonText = clone ? L.Text("克隆") : L.Text("创建") };
        bool import = false;
        if (!clone)
        {
            var link = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new(12, 10, 12, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var row = Views.HistoryVisuals.Grid(GridLength.Auto, new(1, GridUnitType.Star), GridLength.Auto);
            row.ColumnSpacing = 10;
            Place(row, Icon("\uE8E5", 19, Green));
            var caption = new StackPanel { Spacing = 2 };
            caption.Children.Add(Label(L.Text("导入已有工程"), 15, Green, true));
            var desc = Label(L.Text("简易模式 · 选择文件、设置编码并保存首个版本"), 12, Muted);
            desc.TextWrapping = TextWrapping.Wrap;
            caption.Children.Add(desc);
            Place(row, caption, column: 1);
            Place(row, Icon("\uE76C", 12), column: 2);
            link.Content = row;
            Chrome.Name(link, L.Text("导入已有工程"));
            link.Click += (_, _) => { import = true; dialog.Hide(); };
            fields.Children.Add(link);
            fields.Children.Add(new Border { Background = Brush(Line), Height = 1 });
            fields.Children.Add(Label(L.Text("直接初始化"), 14, Ink, true));
        }
        fields.Children.Add(path); fields.Children.Add(browse); if (!clone) fields.Children.Add(ignore);
        var result = await dialog.ShowAsync();
        if (import)
        {
            var wizard = new Views.ImportWizard(this, frame.XamlRoot, frame.ActualTheme, path.Text.Trim());
            if (await wizard.ShowAsync() is not { } opened) return;
            if (wizard.Created)
            {
                Settings.SimpleRepositories.Add(opened.Root);
                Settings.Save();
            }
            await OpenRepositoryAsync(opened);
            if (wizard.Created && current?.Repository == opened) await current.ShowAsync("history");
            return;
        }
        if (result != ContentDialogResult.Primary) return;
        var target = path.Text.Trim();
        if (!Path.IsPathFullyQualified(target)) throw new ArgumentException(L.Text("请输入完整的目标目录路径。"));
        if (clone && string.IsNullOrWhiteSpace(url.Text)) throw new ArgumentException(L.Text("请输入源仓库地址。"));
        if (clone) await NetworkAsync(L.Text("克隆"), async token => await OpenRepositoryAsync(await GitRepository.CloneAsync(url.Text.Trim(), target, token)));
        else
        {
            var repo = await GitRepository.InitAsync(target);
            var preserved = ignore.SelectedIndex > 0 && !await repo.CreateIgnoreFileAsync((string)ignore.SelectedItem);
            await OpenRepositoryAsync(repo);
            if (preserved)
            {
                message.Title = L.Text("仓库已打开"); message.Message = L.Text("已保留目录中原有的 .gitignore。");
                message.Severity = InfoBarSeverity.Informational; message.IsOpen = true;
            }
        }
    });
}
