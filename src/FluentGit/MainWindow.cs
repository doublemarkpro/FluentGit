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
    private readonly Grid tabs = new() { ColumnSpacing = 8, Padding = new(14, 3, 14, 6) };
    private readonly StackPanel tabList = Row(5);
    private readonly ScrollViewer tabScroll = new();
    private readonly Button openTab;
    private readonly Grid workspaceHost = new(), zoomHost = new();
    private readonly MenuBar menuBar = new();
    internal ClientSettings Settings { get; } = ClientSettings.Load();
    private readonly Stack<string> closedTabs = new();
    private readonly ContentControl page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock status = Label("就绪", 12, Muted);
    private readonly TextBlock pathLabel = Label("", 12, Muted);
    private readonly RecentRepositories recent = new();
    private readonly List<RepositoryPage> sessions = [];
    private readonly ProgressBar progress = new() { IsIndeterminate = true, Height = 2, Visibility = Visibility.Collapsed };
    private readonly InfoBar message = new() { IsOpen = false, IsClosable = true, Margin = new(10, 2, 10, 4) };
    private readonly Button cancelNetwork = new() { Visibility = Visibility.Collapsed, Padding = new(8, 1, 8, 1), FontSize = 12 };
    private readonly List<(string Label, CancellationTokenSource Source)> networkRequests = [];
    private RepositoryPage? current;
    private int busyCount;
    private DateTime lastActivated;

    internal MainWindow(string? initialPath)
    {
        Title = "FluentGit";
        GitDiagnostics.Enabled = Settings.TraceGit;
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var area = display.WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min(area.Width, 1380), Math.Min(area.Height, 900)));
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "FluentGit.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        for (int i = 0; i < 6; i++) frame.RowDefinitions.Add(i == 4 ? StarRow() : AutoRow());
        var titleRow = new Grid { Height = 43, Padding = new(18, 0, 0, 0), Background = Brush(CanvasColor) };
        titleRow.ColumnDefinitions.Add(AutoCol()); titleRow.ColumnDefinitions.Add(AutoCol()); titleRow.ColumnDefinitions.Add(StarCol());
        var brand = Row(9);
        brand.Children.Add(BrandMark(23));
        brand.Children.Add(Label("FluentGit", 16, Ink, true));
        titleRow.Children.Add(brand);
        menuBar.Margin = new(14, 0, 0, 0); Place(titleRow, menuBar, column: 1);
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
        tabs.ColumnDefinitions.Add(StarCol());
        tabs.ColumnDefinitions.Add(AutoCol());
        tabScroll.Content = tabList;
        Place(tabs, tabScroll);
        openTab = IconButton("打开仓库 (Ctrl+O)", "\uE8E5", async (_, _) => await OpenFolderAsync());
        Place(tabs, openTab, column: 1);
        Place(frame, progress, 2);
        Place(frame, message, 3);
        workspaceHost.ColumnDefinitions.Add(AutoCol()); workspaceHost.ColumnDefinitions.Add(StarCol());
        var zoomBox = new Viewbox { Stretch = Stretch.Uniform, Child = page };
        zoomHost.Children.Add(zoomBox); zoomHost.SizeChanged += (_, _) => UpdateZoom();
        Place(workspaceHost, zoomHost, column: 1); Place(frame, workspaceHost, 4);
        var footer = new Grid { Padding = new(17, 4, 17, 5), ColumnSpacing = 14, BorderBrush = Brush(Line), BorderThickness = new(0, 1, 0, 0) };
        footer.ColumnDefinitions.Add(AutoCol()); footer.ColumnDefinitions.Add(StarCol());
        var live = Row(7);
        live.Children.Add(new Border { Height = 7, Width = 7, Background = Brush(Green), CornerRadius = new(4) });
        live.Children.Add(status);
        cancelNetwork.Click += (_, _) => { if (networkRequests.LastOrDefault().Source is { } source) source.Cancel(); };
        live.Children.Add(cancelNetwork);
        var activity = IconButton("操作记录", "\uE9D9", async (_, _) => await ActivityAsync()); activity.Height = 22; live.Children.Add(activity);
        pathLabel.HorizontalAlignment = HorizontalAlignment.Right;
        Place(footer, live); Place(footer, pathLabel, column: 1);
        Place(frame, footer, 5);
        Content = frame;
        BuildMenus(); ApplyAppearance(); DockTabs(); UpdateNotificationPolling();
        frame.ActualThemeChanged += (_, _) => ApplyPalette();
        SetKeys();
        ShowHome();
        frame.Loaded += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(initialPath)) await OpenAsync(initialPath);
        };
        Activated += async (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated || current is null || busyCount != 0 ||
                current.IsWorking || frame.XamlRoot is null || DateTime.UtcNow - lastActivated < TimeSpan.FromSeconds(2)) return;
            lastActivated = DateTime.UtcNow;
            await current.RefreshSafelyAsync();
        };
    }

    private void SetKeys()
    {
        frame.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        void Bind(VirtualKey key, VirtualKeyModifiers modifiers, Func<Task> action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += async (_, e) => { if (DialogIsOpen()) return; e.Handled = true; await action(); };
            frame.KeyboardAccelerators.Add(accelerator);
        }
        Bind(VirtualKey.O, VirtualKeyModifiers.Control, OpenFolderAsync);
        Bind(VirtualKey.L, VirtualKeyModifiers.Control, OpenPathAsync);
        Bind(VirtualKey.F5, VirtualKeyModifiers.None, () => current?.RefreshSafelyAsync() ?? Task.CompletedTask);
        Bind(VirtualKey.F, VirtualKeyModifiers.Control, () => current?.SearchAsync() ?? Task.CompletedTask);
        Bind(VirtualKey.W, VirtualKeyModifiers.Control, () => { if (current is { IsWorking: false } tab) Close(tab); return Task.CompletedTask; });
        foreach (var cmd in Commands().Where(c => c.Key != VirtualKey.None))
        {
            var key = new KeyboardAccelerator { Key = cmd.Key, Modifiers = cmd.Modifiers };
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
        current = null; Title = "FluentGit"; message.IsOpen = false; pathLabel.Text = ""; status.Text = "就绪";
        page.Content = Home(); DrawTabs();
    }

    private void DrawTabs()
    {
        tabList.Children.Clear();
        void AddTab(string name, string glyph, bool selected, Action choose, RepositoryPage? session = null)
        {
            var group = Row(0);
            var button = Button(name, glyph, (_, _) => choose());
            button.BorderThickness = new(0); button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.MaxWidth = 220;
            if (session is not null)
            {
                ToolTipService.SetToolTip(button, session.Repository.Root);
                AttachTabMenu(button, session);
            }
            group.Children.Add(button);
            if (session is not null)
                group.Children.Add(IconButton("关闭 " + name, "\uE711", (_, _) => { if (!session.IsWorking) Close(session); }));
            tabList.Children.Add(new Border { Child = group, Background = Brush(selected ? Paper : CanvasColor),
                CornerRadius = new(6), BorderBrush = Brush(selected ? Line : CanvasColor), BorderThickness = new(1) });
        }
        AddTab("仓库中心", "\uE80F", current is null, ShowHome);
        foreach (var session in sessions)
            AddTab(TabName(session), "\uE8B7", current == session, () => _ = ActivateAsync(session), session);
        UpdateMenus();
    }
    private void Close(RepositoryPage session)
    {
        int index = sessions.IndexOf(session);
        sessions.Remove(session);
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
        current = session; page.Content = session; pathLabel.Text = session.Repository.Root;
        Title = session.Name + " · FluentGit"; status.Text = "就绪"; message.IsOpen = false;
        DrawTabs(); await session.RefreshSafelyAsync();
    }
    internal async Task OpenAsync(string path) => await RunAsync("打开仓库", async () => await OpenRepositoryAsync(await GitRepository.OpenAsync(path)));
    private async Task OpenRepositoryAsync(GitRepository repository)
    {
        var session = sessions.Find(r => string.Equals(r.Repository.Root, repository.Root, StringComparison.OrdinalIgnoreCase));
        if (session is null)
        {
            session = new RepositoryPage(this, repository);
            sessions.Add(session);
        }
        recent.Visit(repository.Root);
        await ActivateAsync(session);
    }
    internal async Task RunAsync(string label, Func<Task> work)
    {
        var operation = StartActivity(label);
        busyCount++; progress.Visibility = Visibility.Visible; status.Text = label; message.IsOpen = false;
        try { await work(); operation.Result = "完成"; status.Text = "就绪"; }
        catch (OperationCanceledException) { operation.Result = "已取消"; status.Text = "已取消" + label; }
        catch (Exception ex)
        {
            status.Text = label + "失败"; message.Title = status.Text;
            message.Message = string.IsNullOrWhiteSpace(ex.Message) ? $"{ex.GetType().Name} (0x{ex.HResult:X8})" : ex.Message;
            message.Severity = InfoBarSeverity.Error; message.IsOpen = true;
            operation.Result = "失败"; operation.Detail = message.Message;
        }
        finally { operation.Finished = DateTimeOffset.Now; if (--busyCount == 0) progress.Visibility = Visibility.Collapsed; }
    }

    internal async Task NetworkAsync(string label, Func<CancellationToken, Task> work)
    {
        using var source = new CancellationTokenSource();
        networkRequests.Add((label, source));
        cancelNetwork.Content = "取消" + label;
        cancelNetwork.Visibility = Visibility.Visible;
        try { await work(source.Token); }
        finally
        {
            networkRequests.Remove((label, source));
            if (networkRequests.Count == 0) cancelNetwork.Visibility = Visibility.Collapsed;
            else cancelNetwork.Content = "取消" + networkRequests[^1].Label;
        }
    }

    internal async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker(AppWindow.Id) { SettingsIdentifier = "local-repository" };
        return (await picker.PickSingleFolderAsync())?.Path;
    }
    private async Task OpenFolderAsync() => await RunAsync("选择仓库", async () =>
    {
        if (await PickFolderAsync() is string folder) await OpenRepositoryAsync(await GitRepository.OpenAsync(folder));
    });
    private async Task OpenPathAsync() => await RunAsync("打开仓库", async () =>
    {
        if (await PromptAsync("打开仓库", "本地目录", "打开", current?.Repository.Root ?? "") is string path)
            await OpenRepositoryAsync(await GitRepository.OpenAsync(path));
    });
    internal async Task<bool> DialogAsync(string title, object content, string action)
    {
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, Title = title, Content = content,
            PrimaryButtonText = action, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close, RequestedTheme = frame.ActualTheme };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    internal async Task<string?> PromptAsync(string title, string label, string action, string initial = "")
    {
        var input = new TextBox { Header = label, Text = initial, MinWidth = 330 };
        if (!await DialogAsync(title, input, action)) return null;
        if (string.IsNullOrWhiteSpace(input.Text)) throw new ArgumentException("请输入" + label + "。");
        return input.Text.Trim();
    }

    private async Task CreateAsync(bool clone) => await RunAsync(clone ? "克隆仓库" : "新建仓库", async () =>
    {
        var fields = new StackPanel { Spacing = 12, MinWidth = 370 };
        var url = new TextBox { Header = "远程地址或本地源仓库", PlaceholderText = "https://…" };
        if (clone) fields.Children.Add(url);
        var path = new TextBox { Header = "目标目录", PlaceholderText = @"D:\Projects\my-project" };
        var ignore = new ComboBox { Header = ".gitignore 模板", ItemsSource = GitRepository.IgnoreTemplates, SelectedIndex = 0 };
        var browse = Button("选择目录", "\uE8E5", async (_, _) =>
        {
            try { if (await PickFolderAsync() is string folder) path.Text = folder; }
            catch (Exception e) { path.PlaceholderText = e.Message; }
        });
        fields.Children.Add(path); fields.Children.Add(browse); if (!clone) fields.Children.Add(ignore);
        if (!await DialogAsync(clone ? "克隆仓库" : "新建 Git 仓库", fields, clone ? "克隆" : "创建")) return;
        var target = path.Text.Trim();
        if (!Path.IsPathFullyQualified(target)) throw new ArgumentException("请输入完整的目标目录路径。");
        if (clone && string.IsNullOrWhiteSpace(url.Text)) throw new ArgumentException("请输入源仓库地址。");
        if (clone) await NetworkAsync("克隆", async token => await OpenRepositoryAsync(await GitRepository.CloneAsync(url.Text.Trim(), target, token)));
        else
        {
            var repo = await GitRepository.InitAsync(target);
            var preserved = ignore.SelectedIndex > 0 && !await repo.CreateIgnoreFileAsync((string)ignore.SelectedItem);
            await OpenRepositoryAsync(repo);
            if (preserved)
            {
                message.Title = "仓库已打开"; message.Message = "已保留目录中原有的 .gitignore。";
                message.Severity = InfoBarSeverity.Informational; message.IsOpen = true;
            }
        }
    });
}
