using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private sealed class ActivityEntry(string label, string? repo)
    {
        internal string Label { get; } = label;
        internal string? Repo { get; } = repo;
        internal DateTimeOffset Started { get; } = DateTimeOffset.Now;
        internal DateTimeOffset? Finished { get; set; }
        internal string Result { get; set; } = "进行中";
        internal string? Detail { get; set; }
    }
    private readonly List<ActivityEntry> activityLog = [];
    private ActivityEntry StartActivity(string label)
    {
        var entry = new ActivityEntry(label, current?.Name);
        activityLog.Insert(0, entry);
        if (activityLog.Count > 200) activityLog.RemoveAt(activityLog.Count - 1);
        return entry;
    }
    private Task ActivityAsync()
    {
        var log = new StackPanel { Spacing = 9, MinWidth = 370 };
        foreach (var e in activityLog.Where(e => e.Label != "操作记录…"))
        {
            var block = new StackPanel { Spacing = 2 };
            block.Children.Add(Label($"{e.Started:HH:mm:ss}    {e.Label}    {e.Result}", 14, Ink, true));
            var detail = e.Detail ?? (e.Finished is { } end ? $"{e.Repo}  {(end - e.Started).TotalSeconds:F2} 秒" : e.Repo);
            if (!string.IsNullOrWhiteSpace(detail)) { var line = Label(detail, 12, Muted); line.TextWrapping = TextWrapping.Wrap; line.IsTextSelectionEnabled = true; block.Children.Add(line); }
            log.Children.Add(block);
        }
        if (log.Children.Count == 0) log.Children.Add(Label("当前会话暂无操作记录。"));
        return NoticeAsync("操作记录", new ScrollViewer { Content = log, MaxHeight = 440 });
    }

    private async Task PreferencesAsync()
    {
        var theme = new ComboBox { Header = "外观", ItemsSource = new[] { "系统", "浅色", "深色" }, SelectedItem = Settings.Theme };
        var layout = new ToggleSwitch { Header = "垂直仓库标签", IsOn = Settings.VerticalTabs, OnContent = "开启", OffContent = "关闭" };
        var notifications = new ToggleSwitch { Header = "定期读取当前仓库的 GitHub 未读通知", IsOn = Settings.PollNotifications, OnContent = "开启", OffContent = "关闭" };
        var trace = new ToggleSwitch { Header = "在 Git 命令记录中显示命令名、耗时和退出码", IsOn = Settings.TraceGit, OnContent = "开启", OffContent = "关闭" };
        var zoom = new NumberBox
        {
            Header = "工作区缩放（%）",
            Minimum = 70,
            Maximum = 160,
            SmallChange = 10,
            Value = Settings.Zoom,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var form = new StackPanel { Spacing = 13, MinWidth = 340 };
        form.Children.Add(theme); form.Children.Add(layout); form.Children.Add(zoom); form.Children.Add(notifications); form.Children.Add(trace);
        if (!await DialogAsync("偏好设置", form, "应用")) return;
        Settings.Theme = theme.SelectedItem as string ?? "系统"; Settings.VerticalTabs = layout.IsOn; Settings.PollNotifications = notifications.IsOn;
        Settings.Zoom = double.IsFinite(zoom.Value) ? Math.Clamp((int)zoom.Value, 70, 160) : 100;
        FluentGit.Core.GitDiagnostics.Enabled = Settings.TraceGit = trace.IsOn;
        Settings.Save(); ApplyAppearance(); DockTabs(); UpdateZoom(); UpdateNotificationPolling();
    }

    private sealed record LaunchItem(string Text, Func<Task> Run)
    {
        public override string ToString() => Text;
    }
    private async Task QuickLaunchAsync()
    {
        var all = Commands().Where(c => c.Text != "快速启动…" && Available(c))
            .Select(c => new LaunchItem(c.Group + "   /   " + c.Text, c.Execute)).ToList();
        if (current is { } session) all.AddRange(session.ReferenceCommands().Select(r => new LaunchItem("引用   /   " + r.Text, r.Run)));
        all.AddRange(recent.Paths.Select(p => new LaunchItem("仓库   /   " + p, () => OpenAsync(p))));
        var search = new TextBox { PlaceholderText = "搜索命令、分支、标签或仓库路径", MinWidth = 350 };
        var list = new ListView { MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
        void Filter() { list.ItemsSource = all.Where(r => r.Text.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Take(100).ToArray(); list.SelectedIndex = 0; }
        search.TextChanged += (_, _) => Filter(); Filter();
        var form = new StackPanel { Spacing = 8 }; form.Children.Add(search); form.Children.Add(list);
        var dlg = new ContentDialog { Title = "快速启动", Content = form, XamlRoot = frame.XamlRoot, PrimaryButtonText = "执行", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary };
        bool picked = false;
        list.DoubleTapped += (_, _) => { picked = list.SelectedItem is not null; if (picked) dlg.Hide(); };
        search.KeyDown += (_, e) => { if (e.Key == VirtualKey.Down && list.Items.Count > 0) { list.Focus(FocusState.Keyboard); e.Handled = true; } };
        var result = await dlg.ShowAsync();
        if ((picked || result == ContentDialogResult.Primary) && list.SelectedItem is LaunchItem choice) await RunAsync(choice.Text, choice.Run);
    }

    private async Task WorkspacesAsync()
    {
        var names = new ListView { ItemsSource = Settings.Workspaces.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray(), MaxHeight = 200 };
        var title = new TextBox { Header = "集合名称", MinWidth = 340 };
        var form = new StackPanel { Spacing = 8 }; form.Children.Add(names); form.Children.Add(title);
        names.SelectionChanged += (_, _) => { if (names.SelectedItem is string n) title.Text = n; };
        var preview = Label("", 12, Muted); preview.TextWrapping = TextWrapping.Wrap; form.Children.Add(preview);
        title.TextChanged += (_, _) => preview.Text = Settings.Workspaces.TryGetValue(title.Text.Trim(), out var paths) ? string.Join("\n", paths) : "";
        var dialog = new ContentDialog
        {
            XamlRoot = frame.XamlRoot,
            Title = "工作区集合",
            Content = form,
            PrimaryButtonText = "打开集合",
            SecondaryButtonText = "保存当前标签",
            CloseButtonText = "关闭",
            IsSecondaryButtonEnabled = sessions.Count > 0
        };
        var result = await dialog.ShowAsync(); var name = title.Text.Trim();
        if (result == ContentDialogResult.Secondary && name.Length > 0)
        {
            if (Settings.Workspaces.ContainsKey(name) && !await DialogAsync("更新集合", name, "更新")) return;
            Settings.Workspaces[name] = sessions.Select(s => s.Repository.Root).ToList(); Settings.Save();
        }
        else if (result == ContentDialogResult.Primary && Settings.Workspaces.TryGetValue(name, out var paths))
            foreach (var p in paths) await OpenAsync(p);
    }

    private DispatcherTimer? notificationTimer;
    private bool polling;
    private Dictionary<string, string> lastNotices = new(StringComparer.OrdinalIgnoreCase);
    private void UpdateNotificationPolling()
    {
        if (notificationTimer is null)
        {
            notificationTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            notificationTimer.Tick += async (_, _) => await PollNotificationsAsync();
            Closed += (_, _) => notificationTimer.Stop();
        }
        if (Settings.PollNotifications) notificationTimer.Start(); else notificationTimer.Stop();
    }
    private async Task PollNotificationsAsync()
    {
        if (polling || current is not { } session || !Settings.PollNotifications) return;
        polling = true;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var notices = await session.Repository.GitHubNotificationsAsync(timeout.Token);
            var signature = string.Join("\n", notices);
            if (current != session || !Settings.PollNotifications || signature == lastNotices.GetValueOrDefault(session.Repository.Root)) return;
            lastNotices[session.Repository.Root] = signature;
            if (notices.Count > 0 && !message.IsOpen)
            {
                message.Title = $"{session.Name} · {notices.Count} 条 GitHub 未读通知"; message.Message = notices[0];
                message.Severity = InfoBarSeverity.Informational; message.IsOpen = true;
            }
        }
        catch (Exception ex) { var e = StartActivity("GitHub 通知"); e.Result = "未获取"; e.Detail = ex.Message; e.Finished = DateTimeOffset.Now; }
        finally { polling = false; }
    }
}
