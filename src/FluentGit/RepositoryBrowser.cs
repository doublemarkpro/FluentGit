using FluentGit.Core;
using FluentGit.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryBrowser : Grid
{
    private readonly GitRepository repo;
    private readonly MainWindow window;
    private readonly Func<string, Task> history;
    private readonly Func<string, string, bool, Task> pathHistory;
    private readonly Func<string, Func<Task>, Task> mutate;
    private int version;
    private CancellationTokenSource? previewRead;
    internal void CancelPreview() => previewRead?.Cancel();
    private string lastRev = "", directory = "";
    private string tool = "子模块";
    private string? selectedFile;
    internal void SelectTool(string name) => tool = name;

    internal RepositoryBrowser(MainWindow window, GitRepository repo, Func<string, Task> history, Func<string,string,bool,Task> pathHistory, Func<string, Func<Task>, Task> mutate)
    {
        this.window = window; this.repo = repo; this.history = history; this.pathHistory = pathHistory; this.mutate = mutate;
        Padding = WorkspacePadding; RowSpacing = WorkspaceRowSpacing;
        RowDefinitions.Add(AutoRow()); RowDefinitions.Add(StarRow());
    }
    internal async Task LoadAsync(string view, string? reference)
    {
        int id = ++version;
        CancelPreview();
        Children.Clear();
        var rev = reference ?? "HEAD";
        var title = view switch { "reflog" => L.Text("引用日志"), "ignored" => L.Text("已忽略的文件"), "files" => L.Text("文件树"), "tools" => L.Text("子模块与扩展"), "sizes" => L.Text("文件大小分布"), "benchmark" => L.Text("性能测量"), "requests" => L.Text("拉取请求"), _ => L.Text("仓库概览") };
        var heading = new Grid { ColumnSpacing = 9 };
        UiText.BindHeaderHeight(heading);
        heading.ColumnDefinitions.Add(AutoCol()); heading.ColumnDefinitions.Add(StarCol());
        Place(heading, Label(title, WorkspaceTitleSize, Ink, true));
        if (view == "files") Place(heading, Label(rev, 13, Green, true), column: 1);
        Place(this, heading);
        switch (view)
        {
            case "files":
                if (rev != lastRev) { directory = ""; selectedFile = null; lastRev = rev; }
                if (reference is null && !(await repo.SnapshotAsync()).HasHead)
                {
                    if (id == version) Place(this, Empty(L.Text("首个提交完成后即可浏览文件。")), 1);
                    break;
                }
                if (version == id) await FilesAsync(rev, id);
                break;
            case "reflog": await LogAsync(id); break;
            case "ignored":
                var paths = await repo.IgnoredPathsAsync();
                if (id == version) Place(this, paths.Count == 0 ? Empty(L.Text("当前工作树没有已忽略的文件。")) : new ListView { ItemsSource = paths }, 1);
                break;
            case "tools": await ToolsAsync(id); break;
            case "sizes": await SizesAsync(rev,id); break;
            case "benchmark": Benchmark(id); break;
            case "requests": await RequestsAsync(id); break;
            default: await SummaryAsync(id); break;
        }
    }
    private static Border Empty(string text) => new() { Background = Brush(CanvasColor), CornerRadius = new(8), Padding = new(20),
        VerticalAlignment = VerticalAlignment.Top, Child = Label(text, 14, Muted) };
    private static ScrollViewer ReadingPane(FrameworkElement block) => new() { Content = block, Padding = new(12),
        Background = Brush("#F8FAF8"), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private static TextBlock Code(string text) => new() { Text = text, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 13, IsTextSelectionEnabled = true, Foreground = Brush(Ink) };

    private async Task FilesAsync(string rev, int id)
    {
        IReadOnlyList<TreeEntry> entries;
        try { entries = await repo.TreeAsync(rev, directory); }
        catch (GitException) when (id == version && directory.Length > 0)
        {
            // A checkout can remove the directory currently shown in the HEAD tree.
            directory = ""; selectedFile = null; entries = await repo.TreeAsync(rev, directory);
        }
        if (id != version) return;
        var content = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        content.RowDefinitions.Add(AutoRow()); content.RowDefinitions.Add(StarRow());
        content.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MaxWidth = 325 });
        content.ColumnDefinitions.Add(new() { Width = new(2.2, GridUnitType.Star) });
        var nav = Row();
        var up = IconButton(L.Text("上一级目录"), "\uE74A", async (_, _) =>
        {
            int i = directory.LastIndexOf('/'); directory = i < 0 ? "" : directory[..i]; selectedFile = null;
            await window.RunAsync(L.Text("打开目录"), () => LoadAsync("files", rev));
        });
        up.IsEnabled = directory.Length > 0; nav.Children.Add(up);
        var dirHistory = IconButton(L.Text("查看当前目录历史"), "\uE81C", async (_,_) => await window.RunAsync(L.Text("目录历史"), () => pathHistory(rev, directory, true)));
        nav.Children.Add(dirHistory); nav.Children.Add(Label("/" + directory, 13, Muted)); Place(content, nav);
        var fileActions = new Grid { ColumnSpacing = 6 };
        fileActions.ColumnDefinitions.Add(StarCol());
        fileActions.ColumnDefinitions.Add(AutoCol());
        var controls = Row(5);
        Place(fileActions, controls, column: 1);
        var encoding = new ComboBox { ItemsSource = new[] { L.Text("自动识别"), "UTF-8", "GBK / GB2312" },
            SelectedIndex = 0, MinWidth = 0, MaxWidth = 146 };
        Chrome.Name(encoding, L.Text("预览编码"));
        ToolTipService.SetToolTip(encoding, L.Text("仅改变当前文件的显示编码，不修改源码。"));
        var location = Label(L.Text("选择文件"), 13, Ink, true);
        Place(fileActions, location);
        var list = new ListView { ItemsSource = entries, SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        var body = new FileCodePreview(); var scroll = ReadingPane(body);
        async Task ShowAsync(bool blame)
        {
            if (id != version) return;
            CancelPreview();
            if (list.SelectedItem is not TreeEntry entry || entry.Type == "tree") return;
            using var request = new CancellationTokenSource();
            previewRead = request;
            selectedFile = entry.Path;
            if (body.Content == null) location.Text = L.Text("正在打开 ") + entry.Name;
            try
            {
                var text = entry.Type == "commit" ? L.Text("此目录引用子模块提交。") : blame
                    ? await repo.BlameAsync(entry.Path, rev, request.Token) : await repo.FileTextAsync(rev, entry.Path, request.Token,
                        (PreviewEncoding)Math.Max(0, encoding.SelectedIndex));
                request.Token.ThrowIfCancellationRequested();
                await body.ShowAsync(text, entry.Type == "blob" && !blame ? entry.Path : null, request.Token);
                request.Token.ThrowIfCancellationRequested();
                location.Text = entry.Name;
                ToolTipService.SetToolTip(location, entry.Path);
                scroll.ChangeView(0, 0, null, true);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (System.Text.DecoderFallbackException) when (!request.IsCancellationRequested)
            {
                await body.ShowAsync(L.Text("当前编码无法显示这个文件，请切换为自动识别或 UTF-8。"), null, request.Token);
                location.Text = entry.Name;
            }
            finally { if (previewRead == request) previewRead = null; }
        }
        var showFile = Button(L.Text("内容"), "\uE8A5", async (_, _) => await window.RunAsync(L.Text("读取文件"), () => ShowAsync(false)));
        var showBlame = Button(L.Text("逐行追溯"), "\uE81C", async (_, _) => await window.RunAsync(L.Text("逐行追溯"), () => ShowAsync(true)));
        var fileHistory = IconButton(L.Text("查看文件历史"),"\uE81C",async (_,_) =>
        {
            if (list.SelectedItem is TreeEntry e) await window.RunAsync(L.Text("文件历史"), () => pathHistory(rev,e.Path,false));
        });
        var timeline = IconButton(L.Text("文件时间轴"), "\uE9D2", (_, _) =>
        {
            if (list.SelectedItem is TreeEntry { Type: "blob" } file)
                ProfessionalPane.Timeline(this, repo, rev, file.Path);
        });
        controls.Children.Add(showFile); controls.Children.Add(showBlame); controls.Children.Add(fileHistory);
        controls.Children.Add(timeline);
        controls.Children.Add(encoding);
        ToolTipService.SetToolTip(showFile, L.Text("内容"));
        ToolTipService.SetToolTip(showBlame, L.Text("逐行追溯"));
        fileActions.SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Width < 500 * Math.Max(1, location.FontSize / 13);
            foreach (var button in new[] { showFile, showBlame })
            {
                ((StackPanel)button.Content).Children[1].Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                button.Padding = compact ? new(8, 6, 8, 6) : new(12, 6, 12, 6);
            }
            encoding.MaxWidth = Math.Clamp(args.NewSize.Width * .35, 80, 146);
        };
        encoding.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is TreeEntry { Type: "blob" } e && e.Path == selectedFile)
                await window.RunAsync(L.Text("读取文件"), () => ShowAsync(false));
        };
        Place(content, fileActions, column: 1);
        list.SelectionChanged += async (_, _) =>
        {
            timeline.IsEnabled = encoding.IsEnabled = fileHistory.IsEnabled = showFile.IsEnabled = showBlame.IsEnabled = list.SelectedItem is TreeEntry { Type: "blob" };
            if (list.SelectedItem is TreeEntry next && selectedFile != next.Path) encoding.SelectedIndex = 0;
            if (list.SelectedItem is TreeEntry { Type: "tree" } folder)
            {
                directory = folder.Path; selectedFile = null;
                await window.RunAsync(L.Text("打开目录"), () => LoadAsync("files", rev));
            }
            else await window.RunAsync(L.Text("读取文件"), () => ShowAsync(false));
        };
        Place(content, list, 1); Place(content, scroll, 1, 1); Place(this, content, 1);
        timeline.IsEnabled = encoding.IsEnabled = fileHistory.IsEnabled = showFile.IsEnabled = showBlame.IsEnabled = false;
        if (selectedFile is not null) list.SelectedItem = entries.FirstOrDefault(e => e.Path == selectedFile);
    }

    private async Task LogAsync(int id)
    {
        var records = await repo.ReflogAsync();
        if (id != version) return;
        if (records.Count == 0) { Place(this, Empty(L.Text("此仓库暂无 HEAD 引用日志。")), 1); return; }
        var grid = new Grid { RowSpacing = 10 }; grid.RowDefinitions.Add(AutoRow()); grid.RowDefinitions.Add(StarRow());
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        foreach (var item in records)
        {
            var label = Label(item.Selector + "    " + item.Hash[..8] + "    " + item.Message, 13);
            list.Items.Add(new ListViewItem { Content = label, Tag = item });
        }
        ReflogEntry? Selected() => (list.SelectedItem as ListViewItem)?.Tag as ReflogEntry;
        var actions = Row();
        actions.Children.Add(Button(L.Text("查看提交"), "\uE81C", async (_, _) => { if (Selected() is { } e) await history(e.Hash); }));
        actions.Children.Add(Button(L.Text("恢复为新分支"), BranchGlyph, async (_, _) =>
        {
            if (Selected() is not { } e) return;
            await window.RunAsync(L.Text("恢复提交"), async () =>
            {
                if (await window.PromptAsync(L.Text("从 ") + e.Hash[..8] + L.Text(" 恢复"), L.Text("新分支名称"), L.Text("创建分支")) is string name)
                    await mutate(L.Text("恢复提交"), () => repo.CreateBranchAsync(name, e.Hash));
            });
        }));
        list.SelectedIndex = 0; Place(grid, actions); Place(grid, list, 1); Place(this, grid, 1);
    }
    private async Task SummaryAsync(int id)
    {
        var summaryTask = repo.SummaryAsync(); var snapshotTask = repo.SnapshotAsync();
        await Task.WhenAll(summaryTask, snapshotTask);
        var summary = summaryTask.Result; var snapshot = snapshotTask.Result;
        if (id != version) return;
        var stream = new StackPanel { Spacing = 18 };
        var stats = new Grid { ColumnSpacing = 12 };
        void Metric(int value, string label)
        {
            int column = stats.ColumnDefinitions.Count; stats.ColumnDefinitions.Add(StarCol());
            var stack = new StackPanel { Spacing = 4 }; stack.Children.Add(Label(label, 13, Muted)); stack.Children.Add(Label(value.ToString("N0"), 29, Green, true));
            Place(stats, new Border { Child = stack, Padding = new(16), Background = Brush(CanvasColor), CornerRadius = new(8) }, column: column);
        }
        Metric(summary.Commits, L.Text("提交")); Metric(summary.Authors.Count, L.Text("贡献者")); Metric(snapshot.Branches.Count(b => !b.Remote), L.Text("本地分支")); Metric(snapshot.Tags.Count, L.Text("标签"));
        stream.Children.Add(stats);
        stream.Children.Add(await ActivityPanelAsync(id, snapshot));
        if (id != version) return;
        stream.Children.Add(Label(L.Text("贡献者提交数"), 18, Ink, true));
        foreach (var (name, count) in summary.Authors.Take(25))
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new() { Width = new(170) }); row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(new() { Width = new(58) });
            Place(row, Label(name)); Place(row, new ProgressBar { Maximum = summary.Authors[0].Count, Value = count, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush(Green) }, column: 1);
            Place(row, Label(count.ToString("N0"), 13, Muted), column: 2); stream.Children.Add(row);
        }
        if (summary.Commits == 0) stream.Children.Add(Empty(L.Text("首个提交完成后即可查看贡献者统计。")));
        Place(this, new ScrollViewer { Content = stream }, 1);
    }
}
