using System.Diagnostics;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private sealed record ShellCommand(string Group, string Text, Func<Task> Execute, bool RepositoryOnly = false,
        VirtualKey Key = VirtualKey.None, VirtualKeyModifiers Modifiers = VirtualKeyModifiers.Control, bool WorktreeOnly = false,
        bool StartsSection = false, bool? VerticalPosition = null, bool InSimple = false);
    private readonly List<(MenuFlyoutItem Item, ShellCommand Cmd)> menuItems = [];
    private bool CommandVisible(ShellCommand c) => !c.RepositoryOnly || current?.IsSimple != true || c.InSimple;
    private bool Available(ShellCommand c) => CommandVisible(c) && (!c.RepositoryOnly || current != null) && (!c.WorktreeOnly || current is { Repository.IsBare: false });
    private const VirtualKeyModifiers CtrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers CtrlAlt = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu;
    private IReadOnlyList<ShellCommand> Commands() =>
    [
        new(L.Text("文件"), L.Text("打开本地仓库…"), OpenFolderAsync, Key: VirtualKey.O),
        new(L.Text("文件"), L.Text("输入仓库路径…"), OpenPathAsync, Key: VirtualKey.L),
        new(L.Text("文件"), L.Text("克隆仓库…"), () => CreateAsync(true)), new(L.Text("文件"), L.Text("新建仓库…"), () => CreateAsync(false)),
        new(L.Text("文件"), L.Text("仓库中心"), () => { ShowHome(); return Task.CompletedTask; }, Key: VirtualKey.T, StartsSection: true),
        new(L.Text("文件"), L.Text("快速启动…"), QuickLaunchAsync, Key: VirtualKey.P),
        new(L.Text("文件"), L.Text("关闭标签"), () => { if (current is {IsWorking:false} s) Close(s); return Task.CompletedTask; }, true, VirtualKey.W, StartsSection: true, InSimple: true),
        new(L.Text("文件"), L.Text("恢复上次关闭的标签"), RestoreAsync, Key: VirtualKey.T, Modifiers: CtrlShift),
        new(L.Text("文件"), L.Text("工作区集合…"), WorkspacesAsync),
        new(L.Text("文件"), L.Text("外部编辑器与比较工具…"), async () => { await Views.ExternalTools.ConfigureAsync(frame.XamlRoot); }, StartsSection: true),
        new(L.Text("文件"), L.Text("管理自定义操作…"), () => Views.CustomActionsDialog.ManageAsync(frame.XamlRoot, current?.Repository)),
        new(L.Text("文件"), L.Text("仓库 SSH 与签名设置…"), () => current!.SettingsAsync(), true),
        new(L.Text("文件"), L.Text("GitHub 账户…"), () => current!.ShowToolAsync("GitHub 账户"), true),
        new(L.Text("文件"), L.Text("偏好设置…"), PreferencesAsync, StartsSection: true),
        new(L.Text("文件"), L.Text("检查更新…"), CheckForUpdatesAsync),
        new(L.Text("文件"), L.Text("退出"), () => { Close(); return Task.CompletedTask; }, StartsSection: true),
        new(L.Text("视图"), L.Text("简易模式 / 专业模式"), () => current!.ToggleModeAsync(), true, WorktreeOnly: true, InSimple: true),
        new(L.Text("视图"), L.Text("本地更改"), () => current!.ShowAsync("changes"), true, VirtualKey.Number1, WorktreeOnly: true, StartsSection: true, InSimple: true),
        new(L.Text("视图"), L.Text("提交历史"), () => current!.ShowAsync("history"), true, VirtualKey.Number2, InSimple: true),
        new(L.Text("视图"), L.Text("查找"), () => current!.SearchAsync(), true, VirtualKey.F, InSimple: true),
        new(L.Text("视图"), L.Text("定位 HEAD"), () => current!.ShowHeadAsync(), true, StartsSection: true),
        new(L.Text("视图"), L.Text("提交图筛选…"), () => current!.GraphOptionsAsync(), true),
        new(L.Text("视图"), L.Text("展开或收起提交详情"), () => current!.ToggleDetailsAsync(), true, VirtualKey.D, CtrlShift),
        new(L.Text("视图"), L.Text("引用日志"), () => current!.ShowAsync("reflog"), true, StartsSection: true),
        new(L.Text("视图"), L.Text("已忽略的文件"), () => current!.ShowAsync("ignored"), true, WorktreeOnly:true),
        new(L.Text("视图"), L.Text("切换引用日志或忽略文件"), () => current!.ToggleAuxiliaryViewAsync(), true, (VirtualKey)0xBE, CtrlShift),
        new(L.Text("视图"), L.Text("任务中心…"), ActivityAsync, StartsSection: true),
        new(L.Text("视图"), L.Text("Git 命令记录…"), () =>
        {
            var logs = FluentGit.Core.GitDiagnostics.Snapshot();
            if (logs.Count == 0) return NoticeAsync(L.Text("Git 命令记录"), Settings.TraceGit ? L.Text("运行 Git 操作后，记录会出现在这里。") : L.Text("请在偏好设置中开启 Git 命令记录。"));
            return NoticeAsync(L.Text("Git 命令记录"), new ListView { MaxHeight = 410,
                ItemsSource = logs.Select(e => L.Format($"{e.Started:HH:mm:ss}   {e.Command}    {e.Duration.TotalMilliseconds:N0} ms    退出码 {e.ExitCode}    {Path.GetFileName(e.Directory)}")).ToArray() });
        }),
        new(L.Text("仓库"), L.Text("刷新"), () => current!.RefreshSafelyAsync(), true, VirtualKey.F5, VirtualKeyModifiers.None, InSimple: true),
        new(L.Text("仓库"), L.Text("获取…"), () => current!.FetchSelectedAsync(), true, VirtualKey.F, CtrlShift, StartsSection: true),
        new(L.Text("仓库"), L.Text("拉取…"), () => current!.SyncAsync(false), true, VirtualKey.L, CtrlShift, true),
        new(L.Text("仓库"), L.Text("推送…"), () => current!.SyncAsync(true), true, VirtualKey.P, CtrlShift),
        new(L.Text("仓库"), L.Text("储藏更改…"), () => current!.StashAsync(), true, VirtualKey.H, CtrlShift, true, StartsSection: true),
        new(L.Text("仓库"), L.Text("新建分支…"), () => current!.NewBranchAsync(), true, VirtualKey.B, CtrlShift, StartsSection: true),
        new(L.Text("仓库"), L.Text("新建标签…"), () => current!.NewTagAsync(), true, VirtualKey.G, CtrlShift),
        new(L.Text("仓库"), L.Text("管理工作树…"), () => current!.WorktreesAsync(), true),
        new(L.Text("仓库"), L.Text("应用补丁文件…"), () => current!.ApplyPatchAsync(false), true, WorktreeOnly:true, StartsSection: true),
        new(L.Text("仓库"), L.Text("粘贴并检查补丁…"), () => current!.ApplyPatchAsync(true), true, VirtualKey.V, WorktreeOnly:true),
        new(L.Text("仓库"), L.Text("二分查找…"), () => current!.BisectAsync(), true, WorktreeOnly:true, StartsSection: true),
        new(L.Text("仓库"), L.Text("比较版本…"), () => current!.CompareHeadAsync(), true),
        new(L.Text("仓库"), L.Text("交互式变基…"), () => current!.RebaseAsync(), true, WorktreeOnly:true),
        new(L.Text("仓库"), L.Text("子模块与扩展"), () => current!.ShowAsync("tools"), true, StartsSection: true),
        new(L.Text("仓库"), L.Text("运行自定义操作…"), () => current!.CustomActionsAsync(), true),
        new(L.Text("仓库"), L.Text("仓库统计"), () => current!.ShowAsync("summary"), true, StartsSection: true),
        new(L.Text("仓库"), L.Text("文件大小分布"), () => current!.ShowAsync("sizes"), true),
        new(L.Text("仓库"), L.Text("性能测量"), () => current!.ShowAsync("benchmark"), true),
        new(L.Text("仓库"), L.Text("复制仓库路径"), () => CopyPath(current!), true, StartsSection: true, InSimple: true),
        new(L.Text("仓库"), L.Text("在资源管理器中打开"), () => OpenFolderOrTerminalAsync(current!, false), true, VirtualKey.O, CtrlAlt, InSimple: true),
        new(L.Text("仓库"), L.Text("在终端中打开"), () => OpenFolderOrTerminalAsync(current!, true), true, VirtualKey.T, CtrlAlt),
        new(L.Text("仓库"), L.Text("固件发布…"), OpenFirmwareReleaseAsync, true, StartsSection: true, InSimple: true),
        new(L.Text("仓库"), L.Text("仓库设置…"), () => current!.SettingsAsync(), true, StartsSection: true),
        new(L.Text("工具"), L.Text("跨仓库搜索…"), GlobalSearchAsync, Key: VirtualKey.F, Modifiers: CtrlAlt),
        new(L.Text("工具"), L.Text("文件时间轴…"), FileTimelineAsync, true),
        new(L.Text("工具"), L.Text("分支对比…"), BranchComparisonAsync, true),
        new(L.Text("工具"), L.Text("十六进制对比…"), BinaryCompareAsync),
        new(L.Text("工具"), L.Text("工程编码检查…"), SurveyEncodingsAsync, true, WorktreeOnly: true, InSimple: true),
        new(L.Text("工具"), L.Text("批量转换编码…"), ConvertEncodingAsync, true, WorktreeOnly: true),
        new(L.Text("工具"), L.Text("工程体检…"), () => current!.HealthAsync(), true, WorktreeOnly: true, StartsSection: true, InSimple: true),
        new(L.Text("工具"), L.Text("本地快照…"), () => current!.SnapshotsAsync(), true, WorktreeOnly: true, InSimple: true),
        new(L.Text("工具"), L.Text("仓库备份与迁移…"), MigrationAsync, StartsSection: true),
        new(L.Text("工具"), L.Text("配置备份与导入…"), ProfilesAsync),
        new(L.Text("工具"), L.Text("提交模板…"), TemplatesAsync, StartsSection: true),
        new(L.Text("工具"), L.Text("自定义快捷键…"), ShortcutsAsync),
        new(L.Text("工程"), L.Text("产品工程…"), ProductsAsync),
        new(L.Text("工程"), L.Text("工程构建…"), OpenEngineeringBuildAsync, true, WorktreeOnly: true, InSimple: true),
        new(L.Text("工程"), L.Text("固件版本库…"), OpenFirmwareCatalogAsync),
        new(L.Text("工程"), L.Text("源码归档…"), OpenSourceArchiveAsync, true, InSimple: true),
        new(L.Text("工程"), L.Text("活动仪表盘…"), InsightsAsync, StartsSection: true),
        new(L.Text("工程"), L.Text("定时获取…"), FetchScheduleAsync),
        new(L.Text("固件管理"), L.Text("固件版本库…"), OpenFirmwareCatalogAsync, InSimple: true),
        new(L.Text("固件管理"), L.Text("关联已有固件…"), OpenFirmwareReleaseAsync, true, InSimple: true),
        new(L.Text("固件管理"), L.Text("批量导入历史固件…"), ImportFirmwareBatchAsync, true, InSimple: true),
        new(L.Text("固件管理"), L.Text("备份与迁移固件库…"), MigrateFirmwareAsync, true, InSimple: true),
        new(L.Text("固件管理"), L.Text("多目标构建…"), BuildMatrixAsync, true, WorktreeOnly: true, InSimple: true),
        new(L.Text("固件管理"), L.Text("HEX / BIN 对比…"), CompareFirmwareAsync, StartsSection: true),
        new(L.Text("固件管理"), L.Text("MAP 分析与预算…"), MemoryAnalysisAsync, true, InSimple: true),
        new(L.Text("固件管理"), L.Text("客户交付向导…"), DeliverFirmwareAsync, StartsSection: true),
        new(L.Text("固件管理"), L.Text("客户版本记录…"), DeliveryHistoryAsync),
        new(L.Text("窗口"), L.Text("搜索标签…"), FindTabAsync, Key: VirtualKey.A, Modifiers: CtrlShift),
        new(L.Text("窗口"), L.Text("上一个标签"), () => CycleAsync(-1), Key: VirtualKey.PageUp),
        new(L.Text("窗口"), L.Text("下一个标签"), () => CycleAsync(1), Key: VirtualKey.PageDown),
        new(L.Text("视图"), L.Text("顶部标签栏"), () => SetTabPosition(false), VerticalPosition: false, StartsSection: true),
        new(L.Text("视图"), L.Text("左侧仓库栏"), () => SetTabPosition(true), VerticalPosition: true),
        new(L.Text("窗口"), L.Text("切换明暗主题"), () => { Settings.Theme = Chrome.IsDark ? "浅色" : "深色"; ApplyAppearance(); Settings.Save(); return Task.CompletedTask; }),
        new(L.Text("窗口"), L.Text("放大工作区"), () => SetZoomAsync(Settings.Zoom + 10), Key: VirtualKey.Add, StartsSection: true),
        new(L.Text("窗口"), L.Text("缩小工作区"), () => SetZoomAsync(Settings.Zoom - 10), Key: VirtualKey.Subtract),
        new(L.Text("窗口"), L.Text("还原缩放"), () => SetZoomAsync(100), Key: VirtualKey.Number0),
        new(L.Text("帮助"), L.Text("导出诊断报告…"), DiagnosticsAsync),
        new(L.Text("帮助"), L.Text("关于 FluentGit"), AboutAsync)
    ];

    private Task AboutAsync()
    {
        var about = new StackPanel { Spacing = 8 };
        var brand = Row(10);
        brand.Children.Add(BrandMark(32)); brand.Children.Add(Label("FluentGit " + AppVersion, 18, Ink, true));
        about.Children.Add(brand);
        about.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.Text("Windows x64 · WinUI 3\nGit 操作使用本机 Git for Windows。\n使用 Ctrl+P 可搜索命令、引用及最近仓库。")
                .Replace("Ctrl+P", Settings.Shortcuts.GetValueOrDefault("Ctrl+P", "Ctrl+P")) });
        var author = new HyperlinkButton { Content = "GitHub · @doublemarkpro", NavigateUri = new Uri("https://github.com/doublemarkpro") };
        about.Children.Add(author);
        return NoticeAsync(L.Text("关于 FluentGit"), about);
    }

    private void BuildMenus()
    {
        foreach (var group in Commands().GroupBy(c => c.Group))
        {
            var menu = new MenuBarItem { Title = group.Key };
            foreach (var cmd in group)
            {
                if (cmd.StartsSection && menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
                MenuFlyoutItem item;
                if (cmd.VerticalPosition.HasValue)
                {
                    var choice = new RadioMenuFlyoutItem { Text = cmd.Text, GroupName = "RepositoryTabPosition" };
                    choice.Click += async (_, _) => await RunAsync(cmd.Text, cmd.Execute);
                    item = choice;
                }
                else item = Item(cmd.Text, () => RunAsync(cmd.Text, async () =>
                {
                    var revision = EngineeringCatalog.Revision;
                    await cmd.Execute();
                    if (revision != EngineeringCatalog.Revision && current != null) await current.RefreshFirmwareAsync();
                }));
                if (cmd.Key != VirtualKey.None)
                    item.KeyboardAcceleratorTextOverride = Shortcut(cmd).Text;
                menu.Items.Add(item); menuItems.Add((item, cmd));
            }
            menuBar.Items.Add(menu);
        }
    }
    private void UpdateMenus()
    {
        foreach (var (item, cmd) in menuItems)
        {
            item.IsEnabled = Available(cmd);
            item.Visibility = CommandVisible(cmd) ? Visibility.Visible : Visibility.Collapsed;
            if (item is RadioMenuFlyoutItem choice) choice.IsChecked = cmd.VerticalPosition == Settings.VerticalTabs;
        }
        foreach (var menu in menuBar.Items)
        {
            MenuFlyoutSeparator? pending = null;
            bool hasItem = false;
            foreach (var item in menu.Items)
            {
                if (item is MenuFlyoutSeparator sep) { sep.Visibility = Visibility.Collapsed; pending = sep; }
                else if (item.Visibility == Visibility.Visible)
                {
                    if (pending != null && hasItem) pending.Visibility = Visibility.Visible;
                    pending = null;
                    hasItem = true;
                }
            }
        }
    }
    private bool DialogIsOpen() => frame.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(frame.XamlRoot).Any(p => p.Child is ContentDialog || p.Child is not null && ContainsDialog(p.Child));
    private static bool ContainsDialog(DependencyObject el)
    {
        if (el is ContentDialog) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(el); i++) if (ContainsDialog(VisualTreeHelper.GetChild(el, i))) return true;
        return false;
    }
    private bool TextInputFocused()
    {
        for (var e = FocusManager.GetFocusedElement(frame.XamlRoot) as DependencyObject; e is not null; e = VisualTreeHelper.GetParent(e))
            if (e is TextBox or RichEditBox or PasswordBox) return true;
        return false;
    }

    private async Task NoticeAsync(string title, object content) => await new ContentDialog
    {
        XamlRoot = frame.XamlRoot,
        Title = title,
        Content = content,
        CloseButtonText = L.Text("关闭"),
        RequestedTheme = frame.ActualTheme
    }.ShowAsync();
    private async Task RestoreAsync()
    {
        if (closedTabs.TryPop(out var path)) await OpenAsync(path);
        else status.Text = L.Text("没有已关闭的标签");
    }
    private Task CycleAsync(int step)
    {
        if (sessions.Count == 0) return Task.CompletedTask;
        var at = current is null ? (step > 0 ? -1 : 0) : sessions.IndexOf(current);
        return ActivateAsync(sessions[(at + step + sessions.Count) % sessions.Count]);
    }
    private static Task CopyPath(RepositoryPage s)
    {
        var data = new DataPackage(); data.SetText(s.Repository.Root); Clipboard.SetContent(data); return Task.CompletedTask;
    }
    private static Task OpenFolderOrTerminalAsync(RepositoryPage s, bool terminal)
    {
        var start = terminal ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { WorkingDirectory = s.Repository.Root, UseShellExecute = true }
            : new ProcessStartInfo(s.Repository.Root) { UseShellExecute = true };
        Process.Start(start); return Task.CompletedTask;
    }
    private string TabName(RepositoryPage s) => sessions.Count(x => x.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase)) < 2
        ? s.Name : Path.GetFileName(Path.GetDirectoryName(s.Repository.Root)) + "/" + s.Name;
    private void AttachTabMenu(Button button, RepositoryPage s)
    {
        var menu = new MenuFlyout();
        AddTabPreferences(menu, s);
        menu.Items.Add(Item(L.Text("复制仓库路径"), () => CopyPath(s)));
        menu.Items.Add(Item(L.Text("在资源管理器中打开"), () => RunAsync(L.Text("打开目录"), () => OpenFolderOrTerminalAsync(s, false))));
        menu.Items.Add(Item(L.Text("在终端中打开"), () => RunAsync(L.Text("打开终端"), () => OpenFolderOrTerminalAsync(s, true))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(L.Text("关闭标签"), () => { if (!s.IsWorking) Close(s); return Task.CompletedTask; }));
        menu.Items.Add(Item(L.Text("关闭其他标签"), () => CloseTabs(s, false)));
        menu.Items.Add(Item(L.Text("关闭右侧标签"), () => CloseTabs(s, true)));
        button.ContextFlyout = menu;
        button.PointerPressed += (_, e) => { if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed && !s.IsWorking) { e.Handled = true; Close(s); } };
    }
    private Task SetTabPosition(bool vertical)
    {
        if (Settings.VerticalTabs != vertical)
        {
            Settings.VerticalTabs = vertical;
            DockTabs();
            Settings.Save();
        }
        return Task.CompletedTask;
    }
    private void DockTabs()
    {
        bool vertical = Settings.VerticalTabs;
        var owner = vertical ? workspaceHost : navigation;
        if (owner.Children.Contains(tabs)) { DrawTabs(); return; }
        tabList.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        // Horizontal snap points include child margins but omit StackPanel.Spacing.
        tabList.Spacing = vertical ? 5 : 0;
        tabList.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
        tabs.Width = vertical ? 180 : double.NaN;
        tabs.VerticalAlignment = vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        tabs.Padding = vertical ? new(5, 8, 4, 4) : new(8, 2, 4, 2);
        tabs.RowDefinitions.Clear();
        tabs.RowDefinitions.Add(vertical ? StarRow() : AutoRow());
        if (vertical) tabs.RowDefinitions.Add(AutoRow());
        Grid.SetRow(openTab, vertical ? 1 : 0);
        Grid.SetColumn(openTab, vertical ? 0 : 3);
        Grid.SetColumnSpan(openTab, vertical ? 4 : 1);
        openTab.HorizontalAlignment = vertical ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Grid.SetColumn(tabScroll, vertical ? 0 : 1);
        Grid.SetColumnSpan(tabScroll, vertical ? 4 : 1);
        tabScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        tabScroll.HorizontalScrollMode = vertical ? ScrollMode.Disabled : ScrollMode.Enabled;
        tabScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        var other = vertical ? navigation : workspaceHost;
        if (other.Children.Contains(tabs)) other.Children.Remove(tabs);
        Place(owner, tabs, column: vertical ? 0 : 1);
        DrawTabs();
    }
    internal void SizeNavigation()
    {
        var width = navigation.ActualWidth;
        if (width <= 0) return;
        double preferred = Settings.VerticalTabs ? 180 : (current?.SidebarWidth ?? 219) * Settings.Zoom / 100;
        double leading = Math.Clamp(preferred, 104, Math.Max(104, width - 450));
        brandColumn.Width = destinationColumn.Width = new(leading);
        double modeWidth = modeButton.Visibility == Visibility.Visible ? Math.Max(88, modeButton.ActualWidth) + 12 : 0;
        double room = Math.Max(0, width - leading - modeWidth);
        double fontScale = Math.Max(1, Settings.InterfaceFontSize / 14);
        bool compact = room < 820 * fontScale;
        double commands = current?.IsSimple == true ? 0 : compact ? 6 * RepositoryPage.CompactCommandWidth + 80 * fontScale : 580 * fontScale;
        double fixedWidth = tabs.Padding.Left + tabs.Padding.Right + openTab.Width;
        double minimumTabWidth = Settings.VerticalTabs ? MinimumTabWidth
            : fixedWidth + MinimumTabWidth + (sessions.Count > 1 ? 2 * TabScrollButtonWidth : 0);
        bool compactRowFits = compact && room >= minimumTabWidth + 64 + commands;
        branchHost.MaxWidth = Math.Min(190, room * .22);
        if (compactRowFits)
            branchHost.MaxWidth = Math.Min(branchHost.MaxWidth, room - minimumTabWidth - commands);
        // Give short branch names' unused space to the tabs once the branch has been measured.
        double branchWidth = branchHost.ActualWidth > 0 ? Math.Min(branchHost.ActualWidth, branchHost.MaxWidth) : branchHost.MaxWidth;
        tabs.MaxWidth = Settings.VerticalTabs ? 180 : current == null ? room : Math.Max(minimumTabWidth, room - branchWidth - commands);
        FitTabStrip(tabs.MaxWidth - fixedWidth);
    }
    private void UpdateZoom()
    {
        SizeNavigation();
        if (zoomHost.ActualWidth < 1 || zoomHost.ActualHeight < 1) return;
        page.Width = zoomHost.ActualWidth * 100 / Settings.Zoom;
        page.Height = zoomHost.ActualHeight * 100 / Settings.Zoom;
    }
    private Task SetZoomAsync(int value) { Settings.Zoom = Math.Clamp(value, 70, 160); UpdateZoom(); Settings.Save(); return Task.CompletedTask; }
    private void ApplyAppearance()
    {
        frame.RequestedTheme = Settings.Theme switch { "深色" => ElementTheme.Dark, "浅色" => ElementTheme.Light, _ => ElementTheme.Default };
        ApplyPalette();
    }
    private void ApplyPalette()
    {
        Chrome.ApplyColors(frame.ActualTheme == ElementTheme.Dark,
            Chrome.TryAccent(Settings.AccentColor, out var custom) ? custom : SystemAccent);
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported() && AppWindow?.TitleBar is { } titleBar)
            titleBar.ButtonForegroundColor = Brush(Ink).Color;
    }
}
