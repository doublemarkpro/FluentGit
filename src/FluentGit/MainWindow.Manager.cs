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
        internal string Result { get; set; } = L.Text("进行中");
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
        foreach (var e in activityLog.Where(e => e.Label != L.Text("操作记录…")))
        {
            var block = new StackPanel { Spacing = 2 };
            block.Children.Add(Label($"{e.Started:HH:mm:ss}    {e.Label}    {e.Result}", 14, Ink, true));
            var detail = e.Detail ?? (e.Finished is { } end ? L.Format($"{e.Repo}  {(end - e.Started).TotalSeconds:F2} 秒") : e.Repo);
            if (!string.IsNullOrWhiteSpace(detail)) { var line = Label(detail, 12, Muted); line.TextWrapping = TextWrapping.Wrap; line.IsTextSelectionEnabled = true; block.Children.Add(line); }
            log.Children.Add(block);
        }
        if (log.Children.Count == 0) log.Children.Add(Label(L.Text("当前会话暂无操作记录。")));
        return NoticeAsync(L.Text("操作记录"), new ScrollViewer { Content = log, MaxHeight = 440 });
    }

    private async Task PreferencesAsync()
    {
        string[] themeKeys = ["系统", "浅色", "深色"];
        var theme = new ComboBox { Header = L.Text("主题"), ItemsSource = themeKeys.Select(L.Text).ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(themeKeys, Settings.Theme)) };
        var language = new ComboBox { Header = L.Text("界面语言"), ItemsSource = new[] { "简体中文", "English" }, SelectedIndex = Settings.Language == "en-US" ? 1 : 0 };
        var restartHint = new TextBlock { Text = L.Text("应用后将自动重启并恢复仓库标签。"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        language.SelectionChanged += (_, _) => restartHint.Visibility =
            (language.SelectedIndex == 1) != (Settings.Language == "en-US") ? Visibility.Visible : Visibility.Collapsed;
        var accent = new AccentSelector(Settings.AccentColor, SystemAccent);
        var installedFonts = CodeFontPicker.InstalledFamilies();
        var uiFont = new CodeFontPicker(L.Text("界面字体"), CodeTypeface.Interface, installedFonts);
        var treeFont = new CodeFontPicker(L.Text("文件树代码字体"), CodeTypeface.FileTree, installedFonts);
        var diffFont = new CodeFontPicker(L.Text("提交差异字体"), CodeTypeface.History, installedFonts);
        var layout = new ComboBox { Header = L.Text("仓库标签位置"), ItemsSource = new[] { L.Text("顶部标签栏"), L.Text("左侧仓库栏") }, SelectedIndex = Settings.VerticalTabs ? 1 : 0 };
        var notifications = new ToggleSwitch { IsOn = Settings.PollNotifications };
        var trace = new ToggleSwitch { IsOn = Settings.TraceGit };
        var channel = new ComboBox { Header = L.Text("更新通道"), ItemsSource = new[] { L.Text("稳定版"), L.Text("稳定版和预发布版") },
            SelectedIndex = IncludePreviews ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var zoom = new NumberBox
        {
            Header = L.Text("工作区缩放（%）"),
            Minimum = 70,
            Maximum = 160,
            SmallChange = 10,
            Value = Settings.Zoom,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var general = new StackPanel { Spacing = 12 };
        general.Children.Add(PreferenceColumns(language, theme));
        general.Children.Add(restartHint);
        general.Children.Add(accent);
        general.Children.Add(PreferenceColumns(layout, zoom));
        var fonts = new StackPanel { Spacing = 12 };
        fonts.Children.Add(uiFont); fonts.Children.Add(treeFont); fonts.Children.Add(diffFont);
        var advanced = new StackPanel { Spacing = 12 };
        advanced.Children.Add(channel);
        advanced.Children.Add(PreferenceSwitch(L.Text("定期读取当前仓库的 GitHub 未读通知"), notifications));
        advanced.Children.Add(PreferenceSwitch(L.Text("在 Git 命令记录中显示命令名、耗时和退出码"), trace));

        var sections = new SelectorBar();
        var generalTab = new SelectorBarItem { Text = L.Text("常规") };
        var fontsTab = new SelectorBarItem { Text = L.Text("字体") };
        var advancedTab = new SelectorBarItem { Text = L.Text("高级") };
        sections.Items.Add(generalTab); sections.Items.Add(fontsTab); sections.Items.Add(advancedTab);
        sections.SelectedItem = generalTab;
        var sectionBody = new ContentControl { Content = general, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        sections.SelectionChanged += (_, _) => sectionBody.Content = sections.SelectedItem == fontsTab ? fonts :
            sections.SelectedItem == advancedTab ? advanced : general;
        var form = new StackPanel { Spacing = 12, Margin = new(0, 0, 12, 0), Width = Math.Clamp(frame.ActualWidth - 110, 180, 460) };
        form.Children.Add(sections); form.Children.Add(sectionBody);
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme,
            Title = L.Text("偏好设置"), PrimaryButtonText = L.Text("应用"), CloseButtonText = L.Text("取消"),
            Content = form };
        dialog.SecondaryButtonText = L.Text("恢复默认设置");
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            var defaults = new ClientSettings();
            theme.SelectedIndex = Array.IndexOf(themeKeys, defaults.Theme);
            language.SelectedIndex = defaults.Language == "en-US" ? 1 : 0;
            accent.Select(defaults.AccentColor, SystemAccent);
            uiFont.Select(defaults.InterfaceFontFamily, defaults.InterfaceFontSize);
            treeFont.Select(defaults.TreeFontFamily, defaults.TreeFontSize);
            diffFont.Select(defaults.DiffFontFamily, defaults.DiffFontSize);
            layout.SelectedIndex = defaults.VerticalTabs ? 1 : 0;
            zoom.Value = defaults.Zoom;
            notifications.IsOn = defaults.PollNotifications;
            trace.IsOn = defaults.TraceGit;
            channel.SelectedIndex = AppVersion.Contains('-') ? 1 : 0;
        };
        void FitWidth(object sender, SizeChangedEventArgs e) => form.Width = Math.Clamp(e.NewSize.Width - 110, 180, 460);
        form.Loaded += (_, _) =>
        {
            for (DependencyObject? parent = form; parent != null; parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent))
            {
                if (parent is not ScrollViewer scroller) continue;
                scroller.VerticalScrollMode = ScrollMode.Enabled;
                scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                break;
            }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (accent.Value != null) return;
            args.Cancel = true;
            sections.SelectedItem = generalTab;
            accent.FocusHex();
        };
        frame.SizeChanged += FitWidth;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { frame.SizeChanged -= FitWidth; }
        if (result != ContentDialogResult.Primary || accent.Value is not string color) return;
        var nextLanguage = language.SelectedIndex == 1 ? "en-US" : "zh-CN";
        bool restart = nextLanguage != Settings.Language;
        Settings.Language = nextLanguage;
        Settings.Theme = themeKeys[theme.SelectedIndex]; Settings.AccentColor = color;
        Settings.InterfaceFontFamily = uiFont.FamilyName; Settings.InterfaceFontSize = uiFont.FontSizeValue;
        Settings.TreeFontFamily = treeFont.FamilyName; Settings.TreeFontSize = treeFont.FontSizeValue;
        Settings.DiffFontFamily = diffFont.FamilyName; Settings.DiffFontSize = diffFont.FontSizeValue;
        CodeTypeface.Apply(Settings);
        Settings.VerticalTabs = layout.SelectedIndex == 1; Settings.PollNotifications = notifications.IsOn;
        Settings.Zoom = double.IsFinite(zoom.Value) ? Math.Clamp((int)zoom.Value, 70, 160) : 100;
        FluentGit.Core.GitDiagnostics.Enabled = Settings.TraceGit = trace.IsOn;
        Settings.IncludePreviewUpdates = channel.SelectedIndex == 1;
        Settings.Save();
        if (restart) { RestartForLanguageWhenIdle(); return; }
        ApplyAppearance(); DockTabs(); UpdateZoom(); UpdateNotificationPolling();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? restartTimer;

    private void RestartForLanguageWhenIdle()
    {
        if (restartTimer != null) return;
        restartTimer = DispatcherQueue.CreateTimer();
        restartTimer.Interval = TimeSpan.FromMilliseconds(250);
        restartTimer.Tick += (_, _) =>
        {
            if (busyCount > 0 || sessions.Any(s => s.IsWorking) || DialogIsOpen()) return;
            restartTimer.Stop();
            restartTimer = null;
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                start.ArgumentList.Add("--restore-tabs");
                start.ArgumentList.Add((current == null ? -1 : sessions.IndexOf(current)).ToString(System.Globalization.CultureInfo.InvariantCulture));
                foreach (var session in sessions) start.ArgumentList.Add(session.Repository.Root);
                using var next = System.Diagnostics.Process.Start(start);
                Application.Current.Exit();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                message.Title = L.Text("自动重启失败，请重新打开 FluentGit。");
                message.Message = ex.Message; message.Severity = InfoBarSeverity.Error; message.IsOpen = true;
            }
        };
        restartTimer.Start();
    }

    private static Grid PreferenceColumns(FrameworkElement first, FrameworkElement second)
    {
        var pair = new Grid { ColumnSpacing = 12 };
        pair.RowDefinitions.Add(AutoRow()); pair.RowDefinitions.Add(AutoRow());
        pair.ColumnDefinitions.Add(StarCol()); pair.ColumnDefinitions.Add(StarCol());
        first.HorizontalAlignment = second.HorizontalAlignment = HorizontalAlignment.Stretch;
        Place(pair, first); Place(pair, second, column: 1);
        pair.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 390;
            pair.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            pair.ColumnSpacing = stacked ? 0 : 12;
            pair.RowSpacing = stacked ? 12 : 0;
            Grid.SetColumn(second, stacked ? 0 : 1);
            Grid.SetRow(second, stacked ? 1 : 0);
        };
        return pair;
    }

    private static Grid PreferenceSwitch(string title, ToggleSwitch toggle)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(AutoCol());
        toggle.MinWidth = 0;
        toggle.OnContent = toggle.OffContent = "";
        Name(toggle, title);
        Place(row, new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Place(row, toggle, column: 1);
        return row;
    }

    private sealed record LaunchItem(string Text, Func<Task> Run)
    {
        public override string ToString() => Text;
    }
    private async Task QuickLaunchAsync()
    {
        var all = Commands().Where(c => c.Text != L.Text("快速启动…") && Available(c))
            .Select(c => new LaunchItem(c.Group + "   /   " + c.Text, c.Execute)).ToList();
        if (current is { IsSimple: false } session) all.AddRange(session.ReferenceCommands().Select(r => new LaunchItem(L.Text("引用   /   ") + r.Text, r.Run)));
        all.AddRange(recent.Paths.Select(p => new LaunchItem(L.Text("仓库   /   ") + p, () => OpenAsync(p))));
        var search = new TextBox { PlaceholderText = L.Text("搜索命令、分支、标签或仓库路径"), MinWidth = 350 };
        var list = new ListView { MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
        void Filter() { list.ItemsSource = all.Where(r => r.Text.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Take(100).ToArray(); list.SelectedIndex = 0; }
        search.TextChanged += (_, _) => Filter(); Filter();
        var form = new StackPanel { Spacing = 8 }; form.Children.Add(search); form.Children.Add(list);
        var dlg = new ContentDialog { Title = L.Text("快速启动"), Content = form, XamlRoot = frame.XamlRoot, PrimaryButtonText = L.Text("执行"), CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Primary };
        bool picked = false;
        list.DoubleTapped += (_, _) => { picked = list.SelectedItem is not null; if (picked) dlg.Hide(); };
        search.KeyDown += (_, e) => { if (e.Key == VirtualKey.Down && list.Items.Count > 0) { list.Focus(FocusState.Keyboard); e.Handled = true; } };
        var result = await dlg.ShowAsync();
        if ((picked || result == ContentDialogResult.Primary) && list.SelectedItem is LaunchItem choice) await RunAsync(choice.Text, choice.Run);
    }

    private async Task WorkspacesAsync()
    {
        var names = new ListView { ItemsSource = Settings.Workspaces.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray(), MaxHeight = 200 };
        var title = new TextBox { Header = L.Text("集合名称"), MinWidth = 340 };
        var form = new StackPanel { Spacing = 8 }; form.Children.Add(names); form.Children.Add(title);
        names.SelectionChanged += (_, _) => { if (names.SelectedItem is string n) title.Text = n; };
        var preview = Label("", 12, Muted); preview.TextWrapping = TextWrapping.Wrap; form.Children.Add(preview);
        title.TextChanged += (_, _) => preview.Text = Settings.Workspaces.TryGetValue(title.Text.Trim(), out var paths) ? string.Join("\n", paths) : "";
        var dialog = new ContentDialog
        {
            XamlRoot = frame.XamlRoot,
            Title = L.Text("工作区集合"),
            Content = form,
            PrimaryButtonText = L.Text("打开集合"),
            SecondaryButtonText = L.Text("保存当前标签"),
            CloseButtonText = L.Text("关闭"),
            IsSecondaryButtonEnabled = sessions.Count > 0
        };
        var result = await dialog.ShowAsync(); var name = title.Text.Trim();
        if (result == ContentDialogResult.Secondary && name.Length > 0)
        {
            if (Settings.Workspaces.ContainsKey(name) && !await DialogAsync(L.Text("更新集合"), name, L.Text("更新"))) return;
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
                message.Title = L.Format($"{session.Name} · {notices.Count} 条 GitHub 未读通知"); message.Message = notices[0];
                message.Severity = InfoBarSeverity.Informational; message.IsOpen = true;
            }
        }
        catch (Exception ex) { var e = StartActivity(L.Text("GitHub 通知")); e.Result = L.Text("未获取"); e.Detail = ex.Message; e.Finished = DateTimeOffset.Now; }
        finally { polling = false; }
    }
}
