using System.Diagnostics;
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
        VirtualKey Key = VirtualKey.None, VirtualKeyModifiers Modifiers = VirtualKeyModifiers.Control, bool WorktreeOnly = false);
    private readonly List<(MenuFlyoutItem Item, ShellCommand Cmd)> menuItems = [];
    private bool Available(ShellCommand c) => (!c.RepositoryOnly || current != null) && (!c.WorktreeOnly || current is { Repository.IsBare: false });
    private const VirtualKeyModifiers CtrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers CtrlAlt = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu;
    private IReadOnlyList<ShellCommand> Commands() =>
    [
        new("文件", "打开本地仓库…", OpenFolderAsync),
        new("文件", "克隆仓库…", () => CreateAsync(true)), new("文件", "新建仓库…", () => CreateAsync(false)),
        new("文件", "仓库中心", () => { ShowHome(); return Task.CompletedTask; }, Key: VirtualKey.T),
        new("文件", "快速启动…", QuickLaunchAsync, Key: VirtualKey.P),
        new("文件", "关闭标签", () => { if (current is {IsWorking:false} s) Close(s); return Task.CompletedTask; }, true),
        new("文件", "恢复上次关闭的标签", RestoreAsync, Key: VirtualKey.T, Modifiers: CtrlShift),
        new("文件", "工作区集合…", WorkspacesAsync),
        new("文件", "外部编辑器与比较工具…", async () => { await Views.ExternalTools.ConfigureAsync(frame.XamlRoot); }),
        new("文件", "管理自定义操作…", () => Views.CustomActionsDialog.ManageAsync(frame.XamlRoot, current?.Repository)),
        new("文件", "仓库 SSH 与签名设置…", () => current!.SettingsAsync(), true),
        new("文件", "GitHub 账户…", () => current!.ShowToolAsync("GitHub 账户"), true),
        new("文件", "偏好设置…", PreferencesAsync),
        new("文件", "检查更新…", CheckForUpdatesAsync),
        new("文件", "退出", () => { Close(); return Task.CompletedTask; }),
        new("视图", "本地更改", () => current!.ShowAsync("changes"), true, VirtualKey.Number1, WorktreeOnly: true),
        new("视图", "提交历史", () => current!.ShowAsync("history"), true, VirtualKey.Number2),
        new("视图", "定位 HEAD", () => current!.ShowHeadAsync(), true),
        new("视图", "提交图筛选…", () => current!.GraphOptionsAsync(), true),
        new("视图", "展开或收起提交详情", () => current!.ToggleDetailsAsync(), true, VirtualKey.D, CtrlShift),
        new("视图", "引用日志", () => current!.ShowAsync("reflog"), true),
        new("视图", "已忽略的文件", () => current!.ShowAsync("ignored"), true, WorktreeOnly:true),
        new("视图", "切换引用日志或忽略文件", () => current!.ToggleAuxiliaryViewAsync(), true, (VirtualKey)0xBE, CtrlShift),
        new("视图", "操作记录…", ActivityAsync),
        new("视图", "Git 命令记录…", () =>
        {
            var logs = FluentGit.Core.GitDiagnostics.Snapshot();
            if (logs.Count == 0) return NoticeAsync("Git 命令记录", Settings.TraceGit ? "运行 Git 操作后，记录会出现在这里。" : "请在偏好设置中开启 Git 命令记录。");
            return NoticeAsync("Git 命令记录", new ListView { MaxHeight = 410,
                ItemsSource = logs.Select(e => $"{e.Started:HH:mm:ss}   {e.Command}    {e.Duration.TotalMilliseconds:N0} ms    退出码 {e.ExitCode}    {Path.GetFileName(e.Directory)}").ToArray() });
        }),
        new("仓库", "刷新", () => current!.RefreshSafelyAsync(), true),
        new("仓库", "运行自定义操作…", () => current!.CustomActionsAsync(), true),
        new("仓库", "获取…", () => current!.FetchSelectedAsync(), true, VirtualKey.F, CtrlShift),
        new("仓库", "拉取…", () => current!.SyncAsync(false), true, VirtualKey.L, CtrlShift, true),
        new("仓库", "推送…", () => current!.SyncAsync(true), true, VirtualKey.P, CtrlShift),
        new("仓库", "储藏更改…", () => current!.StashAsync(), true, VirtualKey.H, CtrlShift, true),
        new("仓库", "新建分支…", () => current!.NewBranchAsync(), true, VirtualKey.B, CtrlShift),
        new("仓库", "新建标签…", () => current!.NewTagAsync(), true, VirtualKey.G, CtrlShift),
        new("仓库", "管理工作树…", () => current!.WorktreesAsync(), true),
        new("仓库", "应用补丁文件…", () => current!.ApplyPatchAsync(false), true, WorktreeOnly:true),
        new("仓库", "粘贴并检查补丁…", () => current!.ApplyPatchAsync(true), true, VirtualKey.V, WorktreeOnly:true),
        new("仓库", "二分查找…", () => current!.BisectAsync(), true, WorktreeOnly:true),
        new("仓库", "比较版本…", () => current!.CompareHeadAsync(), true),
        new("仓库", "交互式变基…", () => current!.RebaseAsync(), true, WorktreeOnly:true),
        new("仓库", "子模块与扩展", () => current!.ShowAsync("tools"), true),
        new("仓库", "仓库统计", () => current!.ShowAsync("summary"), true),
        new("仓库", "文件大小分布", () => current!.ShowAsync("sizes"), true),
        new("仓库", "性能测量", () => current!.ShowAsync("benchmark"), true),
        new("仓库", "复制仓库路径", () => CopyPath(current!), true),
        new("仓库", "在资源管理器中打开", () => OpenFolderOrTerminalAsync(current!, false), true, VirtualKey.O, CtrlAlt),
        new("仓库", "在终端中打开", () => OpenFolderOrTerminalAsync(current!, true), true, VirtualKey.T, CtrlAlt),
        new("仓库", "仓库设置…", () => current!.SettingsAsync(), true),
        new("窗口", "上一个标签", () => CycleAsync(-1), Key: VirtualKey.PageUp),
        new("窗口", "下一个标签", () => CycleAsync(1), Key: VirtualKey.PageDown),
        new("窗口", "切换标签栏方向", () => { Settings.VerticalTabs = !Settings.VerticalTabs; DockTabs(); Settings.Save(); return Task.CompletedTask; }),
        new("窗口", "切换明暗主题", () => { Settings.Theme = Chrome.IsDark ? "浅色" : "深色"; ApplyAppearance(); Settings.Save(); return Task.CompletedTask; }),
        new("窗口", "放大工作区", () => SetZoomAsync(Settings.Zoom + 10), Key: VirtualKey.Add),
        new("窗口", "缩小工作区", () => SetZoomAsync(Settings.Zoom - 10), Key: VirtualKey.Subtract),
        new("窗口", "还原缩放", () => SetZoomAsync(100), Key: VirtualKey.Number0),
        new("帮助", "关于 FluentGit", () => NoticeAsync("FluentGit", "Windows x64 · WinUI 3\nGit 操作使用本机 Git for Windows。\n使用 Ctrl+P 可搜索命令、引用及最近仓库。"))
    ];

    private void BuildMenus()
    {
        foreach (var group in Commands().GroupBy(c => c.Group))
        {
            var menu = new MenuBarItem { Title = group.Key };
            foreach (var cmd in group)
            {
                var item = Item(cmd.Text, () => RunAsync(cmd.Text, cmd.Execute));
                if (cmd.Key != VirtualKey.None)
                    item.KeyboardAcceleratorTextOverride = (cmd.Modifiers == CtrlShift ? "Ctrl+Shift+" : cmd.Modifiers == CtrlAlt ? "Ctrl+Alt+" : "Ctrl+") +
                        (cmd.Key == (VirtualKey)0xBE ? "." : cmd.Key is >= VirtualKey.Number0 and <= VirtualKey.Number9 ? ((int)cmd.Key - (int)VirtualKey.Number0).ToString() : cmd.Key.ToString());
                menu.Items.Add(item); menuItems.Add((item, cmd));
            }
            menuBar.Items.Add(menu);
        }
    }
    private void UpdateMenus() { foreach (var (item, cmd) in menuItems) item.IsEnabled = Available(cmd); }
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
        CloseButtonText = "关闭",
        RequestedTheme = frame.ActualTheme
    }.ShowAsync();
    private async Task RestoreAsync()
    {
        if (closedTabs.TryPop(out var path)) await OpenAsync(path);
        else status.Text = "没有已关闭的标签";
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
        menu.Items.Add(Item("复制仓库路径", () => CopyPath(s)));
        menu.Items.Add(Item("在资源管理器中打开", () => RunAsync("打开目录", () => OpenFolderOrTerminalAsync(s, false))));
        menu.Items.Add(Item("在终端中打开", () => RunAsync("打开终端", () => OpenFolderOrTerminalAsync(s, true))));
        menu.Items.Add(Item("关闭其他标签", () => { foreach (var other in sessions.Where(x => x != s && !x.IsWorking).ToArray()) Close(other); return Task.CompletedTask; }));
        button.ContextFlyout = menu;
        button.PointerPressed += (_, e) => { if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed && !s.IsWorking) { e.Handled = true; Close(s); } };
    }
    private void DockTabs()
    {
        bool vertical = Settings.VerticalTabs;
        tabList.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        tabList.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
        tabs.Width = vertical ? 180 : double.NaN;
        tabs.Padding = vertical ? new(5, 8, 4, 4) : new(14, 3, 14, 6);
        tabs.RowDefinitions.Clear();
        tabs.RowDefinitions.Add(vertical ? StarRow() : AutoRow());
        if (vertical) tabs.RowDefinitions.Add(AutoRow());
        Grid.SetRow(openTab, vertical ? 1 : 0);
        Grid.SetColumn(openTab, vertical ? 0 : 1);
        openTab.HorizontalAlignment = vertical ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Grid.SetColumnSpan(tabScroll, vertical ? 2 : 1);
        tabScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        tabScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        var owner = vertical ? workspaceHost : frame;
        var other = vertical ? frame : workspaceHost;
        if (other.Children.Contains(tabs)) other.Children.Remove(tabs);
        if (!owner.Children.Contains(tabs)) Place(owner, tabs, vertical ? 0 : 1);
    }
    private void UpdateZoom()
    {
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
        Chrome.UseDark(frame.ActualTheme == ElementTheme.Dark);
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
            AppWindow.TitleBar.ButtonForegroundColor = Brush(Ink).Color;
    }
}
