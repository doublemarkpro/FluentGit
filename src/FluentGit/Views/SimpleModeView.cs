using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView : Grid
{
    private readonly MainWindow window;
    private readonly GitRepository repo;
    private readonly Func<string, Func<Task>, Task> mutate;
    private readonly Func<Task> addRemote, refresh, professional;
    private readonly Grid navigation = H.Grid(H.Auto, H.Star(), H.Auto);
    private readonly Border body = new();
    private RepositorySnapshot? state;
    private string tab = "changes";
    private string? remote;
    private int generation;
    private CancellationTokenSource? preview;
    private string? receipt;
    private Action<double>? fitNavigation;

    internal SimpleModeView(MainWindow window, GitRepository repo, Func<string, Func<Task>, Task> mutate,
        Func<Task> addRemote, Func<Task> refresh, Func<Task> professional)
    {
        this.window = window;
        this.repo = repo;
        this.mutate = mutate;
        this.addRemote = addRemote;
        this.refresh = refresh;
        this.professional = professional;
        Background = Brush(CanvasColor);
        navigation.ColumnSpacing = 8;
        navigation.SizeChanged += (_, e) => fitNavigation?.Invoke(e.NewSize.Width);
        Padding = new(14, 7, 14, 14);
        RowSpacing = 8;
        H.Rows(this, H.Auto, H.Star());
        Place(this, navigation);
        Place(this, body, 1);
    }

    internal void CancelPreview()
    {
        generation++;
        preview?.Cancel();
        versionSearch?.Cancel();
        versionFiles?.Cancel();
        versionBox = null;
    }

    internal async Task LoadAsync(RepositorySnapshot next)
    {
        if (state?.Branch != next.Branch || state.Detached != next.Detached)
        {
            FlushDraft();
            selected.Clear();
            known.Clear();
            customNote = receipt = selectedVersion = remote = null;
            customNote = Local.Drafts.GetValueOrDefault(next.Branch);
            versionTerm = "";
            attributeSource = null;
            uploadOnSave = false;
        }
        state = next;
        if (remote == null || !next.Remotes.Contains(remote))
        {
            var upstream = next.Branches.FirstOrDefault(b => b.Current)?.UpstreamRemote;
            remote = next.Remotes.FirstOrDefault(r => r == upstream) ?? next.Remotes.FirstOrDefault(r => r == "origin") ?? next.Remotes.FirstOrDefault();
            uploadOnSave = false;
        }
        await RenderAsync();
    }

    internal Task NavigateAsync(string target, string? revision = null) => window.RunAsync(L.Text("加载视图"), async () =>
    {
        tab = target;
        receipt = null;
        if (target != "history" || revision != null) versionTerm = "";
        if (target == "history" && revision != null) selectedVersion = revision;
        await RenderAsync(revision);
    });

    private async Task RenderAsync(string? revision = null)
    {
        if (state is not { } snapshot) return;
        CancelPreview();
        var id = generation;
        body.Child = null;
        navigation.Children.Clear();
        fitNavigation = null;
        var choices = Row(8);
        var lessFrequent = new List<Button>();
        void Link(string key, string title, string glyph)
        {
            bool active = tab == key;
            var link = ActionButton(title, glyph, () => NavigateAsync(key), active);
            if (!active) lessFrequent.Insert(0, link);
            choices.Children.Add(new Border
            {
                Child = link,
                BorderThickness = new(0, 0, 0, 2),
                CornerRadius = new(1),
                BorderBrush = active ? Brush(Green) : null
            });
        }
        Link("changes", L.Text("本次改动"), "\uE8C8");
        Link("history", L.Text("版本记录"), "\uE81C");
        Link("rules", L.Text("忽略规则"), "\uED1A");
        Link("attributes", L.Text("文件属性"), "\uE943");
        if (tab == "memory") Link("memory", L.Text("内存分析"), "\uE9D9");
        Place(navigation, choices);
        var actions = Row(4);
        var original = ReturnBranch(snapshot);
        if (original != null)
        {
            var back = ActionButton(L.Text("返回原分支"), "\uE72B", () => ReturnAsync(snapshot, original), true);
            ToolTipService.SetToolTip(back, L.Text("返回原分支") + " · " + original);
            lessFrequent.Insert(0, back);
            actions.Children.Add(back);
        }
        if (remote != null)
        {
            var status = GitRepository.DescribeSync(snapshot, remote);
            var destination = Label(status + "  ·  " + remote + " / " + GitRepository.UploadBranch(snapshot, remote), 12, Muted);
            destination.HorizontalAlignment = HorizontalAlignment.Right;
            ToolTipService.SetToolTip(destination, destination.Text + "\n" + L.Text("按上次获取的远程记录显示。"));
            Place(navigation, destination, column: 1);
            if (snapshot.Remotes.Count > 1)
            {
                var choose = IconButton(L.Text("选择远程"), "\uE70D", (_, _) => { });
                var menu = new MenuFlyout();
                foreach (var name in snapshot.Remotes)
                    menu.Items.Add(Item(name, () => { remote = name; uploadOnSave = false; return NavigateAsync(tab); }));
                choose.Flyout = menu;
                actions.Children.Add(choose);
            }
            string selectedRemote = remote;
            var sync = ActionButton(L.Text("同步版本"), "\uE895", () => SyncAsync(snapshot, selectedRemote), true);
            ToolTipService.SetToolTip(sync, L.Text("先检查待接收和待上传的版本，确认后才同步。"));
            actions.Children.Add(sync);
        }
        else
        {
            var local = Label(GitRepository.DescribeSync(snapshot, null), 12, Muted);
            local.HorizontalAlignment = HorizontalAlignment.Right;
            Place(navigation, local, column: 1);
            actions.Children.Add(ActionButton(L.Text("添加远程"), "\uE710", addRemote, true));
        }
        actions.Children.Add(IconButton(L.Text("刷新"), "\uE72C", async (_, _) => await refresh()));
        var extra = IconButton(L.Text("工程工具"), "\uE712", (_, _) => { });
        var tools = new MenuFlyout();
        tools.Items.Add(Item(L.Text("工程体检…"), () => (Parent as RepositoryPage)?.HealthAsync() ?? Task.CompletedTask));
        tools.Items.Add(Item(L.Text("本地快照…"), () => (Parent as RepositoryPage)?.SnapshotsAsync() ?? Task.CompletedTask));
        tools.Items.Add(Item(L.Text("撤销中心…"), UndoCenterAsync));
        tools.Items.Add(Item(L.Text("收藏与备注…"), OpenMarksAsync));
        extra.Flyout = tools;
        actions.Children.Add(extra);
        Place(navigation, actions, column: 2);
        // Measure the localized captions once with their real font metrics. Keep
        // sync, refresh and the active section visible even on a zoomed window.
        var sizes = new List<(TextBlock Caption, double Minimum)>();
        void Fit(double width)
        {
            foreach (var (caption, minimum) in sizes)
                caption.Visibility = width < minimum ? Visibility.Collapsed : Visibility.Visible;
        }
        choices.Loaded += (_, _) =>
        {
            if (sizes.Count > 0 || !navigation.Children.Contains(choices)) return;
            var available = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            choices.Measure(available);
            actions.Measure(available);
            double required = choices.DesiredSize.Width + actions.DesiredSize.Width + 2 * navigation.ColumnSpacing + 8;
            foreach (var button in lessFrequent)
            {
                if (button.Content is not Grid content || content.Children.LastOrDefault() is not TextBlock text) continue;
                ToolTipService.SetToolTip(button, ToolTipService.GetToolTip(button) ?? text.Text);
                sizes.Add((text, required));
                required -= text.DesiredSize.Width;
            }
            fitNavigation = Fit;
            Fit(navigation.ActualWidth);
        };

        if (tab == "history") await ShowVersionsAsync(snapshot, id, revision);
        else if (tab == "memory")
        {
            var memory = await window.MemoryPageAsync(repo);
            if (generation == id) body.Child = memory;
        }
        else if (tab == "rules") ShowRules();
        else if (tab == "attributes") ShowAttributes(snapshot);
        else
        {
            var project = await repo.DetectProjectAsync(snapshot);
            if (generation == id) await ShowChangesAsync(snapshot, project);
        }
    }

    private bool Blocked(RepositorySnapshot snapshot) => snapshot.Detached || snapshot.Operation != null ||
        repo.IsBisecting || snapshot.Changes.Any(f => f.Conflict);

    private static Button ActionButton(string title, string glyph, Func<Task> run, bool highlight = false)
    {
        var content = ActionContent(title, glyph, highlight ? Green : Ink, highlight);
        var button = Flat(title, content, run);
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.MinHeight = 32;
        button.Padding = new(7, 5, 7, 5);
        return button;
    }

    private static Button Flat(string name, FrameworkElement content, Func<Task> run)
    {
        var button = new Button
        {
            Content = content,
            Padding = new(6, 5, 6, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new(0)
        };
        Chrome.Name(button, name);
        button.Click += async (_, _) => await run();
        return button;
    }

    private static Grid Bar()
    {
        var row = H.Grid(H.Auto, H.Star(), H.Auto);
        row.Background = Brush(CanvasColor);
        row.ColumnSpacing = 8;
        row.Padding = new(10, 3, 10, 3);
        row.MinHeight = 41;
        row.BorderBrush = Brush(Line);
        row.BorderThickness = new(0, 0, 0, 1);
        return row;
    }

    private static Grid Columns()
    {
        var grid = H.Grid(H.Star(37), H.Star(63));
        grid.ColumnSpacing = 12;
        grid.ColumnDefinitions[0].MinWidth = 264;
        grid.ColumnDefinitions[0].MaxWidth = 540;
        return grid;
    }

    private static TextBlock Hint(string message)
    {
        var text = Label(message, 13, Muted);
        text.TextWrapping = TextWrapping.Wrap;
        text.Margin = new(12, 8, 12, 8);
        return text;
    }

    // Both history and the working tree use the same virtualized diff as professional mode.
    private async Task PreviewAsync(Border host, string path, Func<CancellationToken, Task<string>> read,
        Button? ignore = null)
    {
        preview?.Cancel();
        using var source = new CancellationTokenSource();
        preview = source;
        var grid = new Grid();
        H.Rows(grid, H.Auto, H.Star());
        var header = Bar();
        Place(header, Icon("\uE943", 15, Green));
        var label = Label(path, 13, Ink, true);
        ToolTipService.SetToolTip(label, path);
        Place(header, label, column: 1);
        var tools = Row();
        if (ignore != null) tools.Children.Add(ignore);
        Place(header, tools, column: 2);
        Place(grid, header);
        var viewer = new Border { Child = new ProgressRing { Width = 22, Height = 22, IsActive = true } };
        Place(grid, viewer, 1);
        host.Child = grid;
        try
        {
            string patch = await read(source.Token);
            if (source.IsCancellationRequested) return;
            if (patch.Length > 1_000_000 || patch.Count(c => c == '\n') > 8000)
            {
                viewer.Child = Hint(L.Text("文件较大，请在专业模式中查看完整差异。"));
                return;
            }
            var rows = HistoryDiff.Parse(patch, false);
            if (rows.Count == 0) { viewer.Child = Hint(L.Text("没有可预览的文本差异。")); return; }
            int added = rows.Count(r => r.OldNumber.Length == 0 && r.NewNumber.Length > 0);
            int deleted = rows.Count(r => r.OldNumber.Length > 0 && r.NewNumber.Length == 0);
            if (added + deleted > 0)
            {
                tools.Children.Add(Label("+" + added, 12, "#16755D", true));
                tools.Children.Add(Label("−" + deleted, 12, "#A44543", true));
            }
            var list = H.List(H.DiffTemplate(false), selectable: false);
            H.EnableInlineHighlights(list);
            list.ItemsSource = rows;
            viewer.Child = list;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception e) { viewer.Child = Hint(e.Message); }
        finally { if (preview == source) preview = null; }
    }
}
