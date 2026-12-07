using FluentGit.Core;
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
    private int version, previewVersion;
    private string lastRev = "", directory = "";
    private string tool = "子模块";
    private string? selectedFile;
    internal void SelectTool(string name) => tool = name;

    internal RepositoryBrowser(MainWindow window, GitRepository repo, Func<string, Task> history, Func<string,string,bool,Task> pathHistory, Func<string, Func<Task>, Task> mutate)
    {
        this.window = window; this.repo = repo; this.history = history; this.pathHistory = pathHistory; this.mutate = mutate;
        Padding = new(22, 17, 22, 17); RowSpacing = 13;
        RowDefinitions.Add(AutoRow()); RowDefinitions.Add(StarRow());
    }
    internal async Task LoadAsync(string view, string? reference)
    {
        int id = ++version;
        Children.Clear();
        var rev = reference ?? "HEAD";
        var title = view switch { "reflog" => "引用日志", "ignored" => "已忽略的文件", "files" => "文件树", "tools" => "子模块与扩展", "sizes" => "文件大小分布", "benchmark" => "性能测量", "requests" => "拉取请求", _ => "仓库概览" };
        var heading = Row(12); heading.Children.Add(Label(title, 24, Ink, true));
        if (view == "files") heading.Children.Add(Label(rev, 13, Green, true));
        Place(this, heading);
        switch (view)
        {
            case "files":
                if (rev != lastRev) { directory = ""; selectedFile = null; lastRev = rev; }
                if (reference is null && !(await repo.SnapshotAsync()).HasHead)
                {
                    if (id == version) Place(this, Empty("首个提交完成后即可浏览文件。"), 1);
                    break;
                }
                if (version == id) await FilesAsync(rev, id);
                break;
            case "reflog": await LogAsync(id); break;
            case "ignored":
                var paths = await repo.IgnoredPathsAsync();
                if (id == version) Place(this, paths.Count == 0 ? Empty("当前工作树没有已忽略的文件。") : new ListView { ItemsSource = paths }, 1);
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
    private static ScrollViewer ReadingPane(TextBlock block) => new() { Content = block, Padding = new(12),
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
        var up = IconButton("上一级目录", "\uE74A", async (_, _) =>
        {
            int i = directory.LastIndexOf('/'); directory = i < 0 ? "" : directory[..i]; selectedFile = null;
            await window.RunAsync("打开目录", () => LoadAsync("files", rev));
        });
        up.IsEnabled = directory.Length > 0; nav.Children.Add(up);
        var dirHistory = IconButton("查看当前目录历史", "\uE81C", async (_,_) => await window.RunAsync("目录历史", () => pathHistory(rev, directory, true)));
        nav.Children.Add(dirHistory); nav.Children.Add(Label("/" + directory, 13, Muted)); Place(content, nav);
        var fileActions = Row();
        var location = Label("选择文件", 13, Ink, true);
        location.MaxWidth = 250; fileActions.Children.Add(location);
        var list = new ListView { ItemsSource = entries, SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        var body = Code(""); var scroll = ReadingPane(body);
        async Task ShowAsync(bool blame)
        {
            int request = ++previewVersion;
            if (list.SelectedItem is not TreeEntry entry || entry.Type == "tree") return;
            selectedFile = entry.Path; location.Text = entry.Name;
            var text = entry.Type == "commit" ? "此目录引用子模块提交。" : blame
                ? await repo.BlameAsync(entry.Path, rev) : await repo.FileTextAsync(rev, entry.Path);
            if (id == version && request == previewVersion) body.Text = text;
        }
        var showFile = Button("内容", "\uE8A5", async (_, _) => await window.RunAsync("读取文件", () => ShowAsync(false)));
        var showBlame = Button("逐行追溯", "\uE81C", async (_, _) => await window.RunAsync("逐行追溯", () => ShowAsync(true)));
        var fileHistory = IconButton("查看文件历史","\uE81C",async (_,_) =>
        {
            if (list.SelectedItem is TreeEntry e) await window.RunAsync("文件历史", () => pathHistory(rev,e.Path,false));
        });
        fileActions.Children.Add(showFile); fileActions.Children.Add(showBlame); fileActions.Children.Add(fileHistory);
        Place(content, fileActions, column: 1);
        list.SelectionChanged += async (_, _) =>
        {
            fileHistory.IsEnabled = showFile.IsEnabled = showBlame.IsEnabled = list.SelectedItem is TreeEntry { Type: "blob" };
            if (list.SelectedItem is TreeEntry { Type: "tree" } folder)
            {
                directory = folder.Path; selectedFile = null;
                await window.RunAsync("打开目录", () => LoadAsync("files", rev));
            }
            else await window.RunAsync("读取文件", () => ShowAsync(false));
        };
        Place(content, list, 1); Place(content, scroll, 1, 1); Place(this, content, 1);
        fileHistory.IsEnabled = showFile.IsEnabled = showBlame.IsEnabled = false;
        if (selectedFile is not null) list.SelectedItem = entries.FirstOrDefault(e => e.Path == selectedFile);
    }

    private async Task LogAsync(int id)
    {
        var records = await repo.ReflogAsync();
        if (id != version) return;
        if (records.Count == 0) { Place(this, Empty("此仓库暂无 HEAD 引用日志。"), 1); return; }
        var grid = new Grid { RowSpacing = 10 }; grid.RowDefinitions.Add(AutoRow()); grid.RowDefinitions.Add(StarRow());
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        foreach (var item in records)
        {
            var label = Label(item.Selector + "    " + item.Hash[..8] + "    " + item.Message, 13);
            list.Items.Add(new ListViewItem { Content = label, Tag = item });
        }
        ReflogEntry? Selected() => (list.SelectedItem as ListViewItem)?.Tag as ReflogEntry;
        var actions = Row();
        actions.Children.Add(Button("查看提交", "\uE81C", async (_, _) => { if (Selected() is { } e) await history(e.Hash); }));
        actions.Children.Add(Button("恢复为新分支", BranchGlyph, async (_, _) =>
        {
            if (Selected() is not { } e) return;
            await window.RunAsync("恢复提交", async () =>
            {
                if (await window.PromptAsync("从 " + e.Hash[..8] + " 恢复", "新分支名称", "创建分支") is string name)
                    await mutate("恢复提交", () => repo.CreateBranchAsync(name, e.Hash));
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
        Metric(summary.Commits, "提交"); Metric(summary.Authors.Count, "贡献者"); Metric(snapshot.Branches.Count(b => !b.Remote), "本地分支"); Metric(snapshot.Tags.Count, "标签");
        stream.Children.Add(stats);
        stream.Children.Add(await ActivityPanelAsync(id, snapshot));
        if (id != version) return;
        stream.Children.Add(Label("贡献者提交数", 18, Ink, true));
        foreach (var (name, count) in summary.Authors.Take(25))
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new() { Width = new(170) }); row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(new() { Width = new(58) });
            Place(row, Label(name)); Place(row, new ProgressBar { Maximum = summary.Authors[0].Count, Value = count, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush(Green) }, column: 1);
            Place(row, Label(count.ToString("N0"), 13, Muted), column: 2); stream.Children.Add(row);
        }
        if (summary.Commits == 0) stream.Children.Add(Empty("首个提交完成后即可查看贡献者统计。"));
        Place(this, new ScrollViewer { Content = stream }, 1);
    }
}
