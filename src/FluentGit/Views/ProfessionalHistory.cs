using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class ProfessionalPane
{
    internal static void Global(FrameworkElement owner, string[] opened, string[] activity, string[] recent)
    {
        var pane = new ProfessionalPane(owner, "global", L.Text("跨仓库搜索"));
        var input = new TextBox { PlaceholderText = L.Text("输入关键词后按 Enter"), MinWidth = 90, MaxLength = 512 };
        Chrome.Name(input, L.Text("跨仓库搜索"));
        var scope = new ComboBox { ItemsSource = new[] { L.Text("全部仓库"), L.Text("打开的标签"), L.Text("已勾选统计仓库"), L.Text("最近打开") }, SelectedIndex = 0 };
        Chrome.Name(scope, L.Text("仓库范围"));
        var kind = new ComboBox { ItemsSource = new[] { L.Text("说明、作者或哈希"), L.Text("文件路径"), L.Text("改动的代码") }, SelectedIndex = 0 };
        Chrome.Name(kind, L.Text("搜索范围"));
        var list = List(L.Text("搜索结果"));
        var patch = DiffPanel();
        string summary = "";
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is not ReviewItem { Data: RepositoryMatch hit }) return;
            var commit = hit.Commit;
            await pane.PatchAsync(patch, async token =>
            {
                var repo = await GitRepository.OpenAsync(hit.Root, token);
                return await repo.CommitDiffAsync(commit.Hash, cancellationToken: token);
            }, summary + "  ·  " + Path.GetFileName(hit.Root) + "  ·  " + commit.ShortHash);
        };
        var all = opened.Concat(activity).Concat(recent).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        pane.Status(L.Format($"在 {all.Length} 个本地仓库的所有分支中搜索，每个仓库最多显示 100 条结果。"));
        var warning = Label("", 12, Muted);
        warning.Visibility = Visibility.Collapsed;
        var host = new Grid { RowSpacing = 4 };
        H.Rows(host, H.Auto, H.Star());
        Place(host, warning); Place(host, Columns(list, patch), 1);
        Task Search() => pane.LoadAsync(async token =>
        {
            var paths = scope.SelectedIndex switch { 1 => opened, 2 => activity, 3 => recent, _ => all };
            list.ItemsSource = patch.ItemsSource = null;
            warning.Visibility = Visibility.Collapsed;
            pane.Status(L.Text("正在搜索…"));
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (pane.read?.Token == token && !token.IsCancellationRequested)
                    pane.Status(L.Format($"已搜索 {p.Done}/{p.Total} 个仓库"));
            });
            var result = await GitRepository.SearchRepositoriesAsync(paths, input.Text, (SearchField)kind.SelectedIndex,
                progress: progress, token: token);
            token.ThrowIfCancellationRequested();
            summary = L.Format($"搜索结果 · {result.Hits.Count}") +
                (result.Truncated == 0 ? "" : "  ·  " + L.Text("部分仓库仅显示前 100 条，请缩小范围。"));
            pane.Status(summary);
            if (result.Failed.Count > 0)
            {
                warning.Text = L.Text("无法读取") + "  ·  " + string.Join("  ·  ", result.Failed);
                ToolTipService.SetToolTip(warning, warning.Text);
                warning.Visibility = Visibility.Visible;
            }
            list.ItemsSource = result.Hits.Select(hit => new ReviewItem
            {
                Title = hit.Commit.Subject,
                Details = $"{Path.GetFileName(hit.Root)}  ·  {hit.Commit.ShortHash}  ·  {hit.Commit.Author}  ·  {hit.Commit.Date.ToLocalTime():yyyy-MM-dd}",
                Data = hit
            }).ToArray();
            if (result.Hits.Count > 0) list.SelectedIndex = 0;
        });
        input.KeyDown += async (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; await Search(); } };
        pane.Show(Bar(scope, kind, input, Action(L.Text("搜索"), Search, true)), host);
        input.Focus(FocusState.Programmatic);
    }

    private static AutoSuggestBox Autocomplete(string name, string defaultValue, Func<IEnumerable<string>> options)
    {
        var box = new AutoSuggestBox { MinWidth = 90, PlaceholderText = name, Text = defaultValue };
        Chrome.Name(box, name);
        void Suggest() => box.ItemsSource = options().Where(x => x.Contains(box.Text, StringComparison.OrdinalIgnoreCase)).Take(50).ToArray();
        box.TextChanged += (_, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Suggest(); };
        box.GotFocus += (_, _) => Suggest();
        box.SuggestionChosen += (_, e) => box.Text = e.SelectedItem.ToString();
        return box;
    }

    internal static void Timeline(FrameworkElement owner, GitRepository repo, string rev = "HEAD", string? path = null)
    {
        var pane = new ProfessionalPane(owner, "timeline", L.Text("文件时间轴") + " · " + Path.GetFileName(repo.Root));
        IReadOnlyList<string> paths = [];
        string? head = null;
        var name = Autocomplete(L.Text("选择或输入文件路径"), path ?? "", () => paths);
        var list = List(L.Text("文件时间轴"));
        list.SelectionMode = ListViewSelectionMode.Multiple;
        var patch = DiffPanel();
        var prompt = L.Text("选择两条记录比较文件。再次单击可取消选择。");
        var selection = new Queue<FileEvent>();
        bool changing = false;
        FileEvent? first = null, last = null;
        var binary = Action(L.Text("十六进制对比"), () =>
        {
            if (first != null && last != null)
                Binary(pane.root, repo, first.Hash, first.File.Path, last.Hash, last.File.Path);
            return Task.CompletedTask;
        });
        binary.IsEnabled = false;
        list.SelectionChanged += async (_, _) =>
        {
            if (changing) return;
            var selected = list.SelectedItems.Cast<ReviewItem>().ToList();
            // A keyboard or accessibility command can add a whole range at once, even from no selection.
            var ordered = selected.Select(row => (FileEvent)row.Data).ToArray();
            var kept = selection.Where(ordered.Contains).ToArray();
            selection = new Queue<FileEvent>(kept.Concat(ordered.Where(item => !kept.Contains(item))).TakeLast(2));
            if (selected.Count > selection.Count)
            {
                changing = true;
                try
                {
                    list.SelectedItems.Clear();
                    foreach (var entry in selection)
                        list.SelectedItems.Add(selected.First(row => ReferenceEquals(row.Data, entry)));
                }
                finally { changing = false; }
            }
            first = last = null;
            binary.IsEnabled = false;
            pane.read?.Cancel();
            patch.ItemsSource = null;
            if (selection.Count == 0) { pane.Status(prompt); return; }
            var a = selection.Peek();
            if (selection.Count == 1)
            {
                await pane.PatchAsync(patch, token => repo.CommitDiffAsync(a.Hash, a.File.Path, token),
                    $"{a.Hash[..9]}  ·  {a.File.Path}  ·  {prompt}");
                return;
            }
            var b = selection.Last();
            first = a; last = b;
            binary.IsEnabled = a.File.Status != "D" && b.File.Status != "D";
            await pane.PatchAsync(patch, token => repo.TimelineDiffAsync(a, b, token),
                $"{a.Hash[..9]}  {a.File.Path}   →   {b.Hash[..9]}  {b.File.Path}");
        };

        Task Search() => pane.LoadAsync(async token =>
        {
            changing = true;
            list.ItemsSource = patch.ItemsSource = null;
            selection.Clear();
            changing = false;
            binary.IsEnabled = false;
            string target = name.Text.Replace('\\', '/');
            pane.Status(L.Text("正在读取提交…"));
            var result = await repo.FileTimelineAsync(head ?? rev, target, token);
            token.ThrowIfCancellationRequested();
            list.ItemsSource = result.Select(item => new ReviewItem
            {
                Title = item.File.Status + "  ·  " + item.Subject,
                Details = $"{item.Date.ToLocalTime():yyyy-MM-dd}  ·  {item.Hash[..9]}  ·  {item.Author}  ·  {item.File.Path}",
                Data = item
            }).ToArray();
            pane.Status(result.Count == 0 ? L.Text("没有匹配的版本") : prompt);
            if (result.Count > 0) list.SelectedIndex = 0;
        });
        name.QuerySubmitted += async (_, _) => await Search();
        pane.Show(Bar(name, Action(L.Text("查看历史"), Search, true), binary), Columns(list, patch));
        _ = pane.LoadAsync(async token =>
        {
            head = await repo.ResolveCommitAsync(rev, token);
            paths = await repo.FilesAtAsync(head, token);
            token.ThrowIfCancellationRequested();
            if (path != null) await Search();
            else
            {
                pane.Status(prompt);
                name.ItemsSource = paths.Take(50).ToArray();
                name.Focus(FocusState.Programmatic);
            }
        });
    }

    internal static void Branches(FrameworkElement owner, GitRepository repo)
    {
        var pane = new ProfessionalPane(owner, "branches", L.Text("分支对比") + " · " + Path.GetFileName(repo.Root));
        IReadOnlyList<string> choices = [];
        var left = Autocomplete(L.Text("左侧版本"), "HEAD", () => choices);
        var right = Autocomplete(L.Text("右侧版本"), "", () => choices);
        var kind = new ComboBox { MinWidth = 165, SelectedIndex = -1 };
        Chrome.Name(kind, L.Text("显示范围"));
        var list = List(L.Text("比较结果"));
        var patch = DiffPanel();
        BranchDifference? result = null;
        string label = "";
        var binary = IconButton(L.Text("十六进制对比"), "\uE943", (_, _) =>
        {
            if (list.SelectedItem is ReviewItem { Data: CommitFile file } && result != null)
                Binary(pane.root, repo, result.Changes.LeftHash, file.Status == "A" ? null : file.OriginalPath ?? file.Path,
                    result.Changes.RightHash, file.Status == "D" ? null : file.Path);
        });
        binary.IsEnabled = false;
        list.SelectionChanged += async (_, _) =>
        {
            binary.IsEnabled = false;
            patch.ItemsSource = null;
            if (result == null || list.SelectedItem is not ReviewItem item) return;
            if (item.Data is CommitFile file)
            {
                binary.IsEnabled = true;
                await pane.PatchAsync(patch, token => repo.ComparisonDiffAsync(result.Changes, file, token), label + "  ·  " + file.Path);
            }
            else if (item.Data is GitCommit commit)
                await pane.PatchAsync(patch, token => repo.CommitDiffAsync(commit.Hash, cancellationToken: token), label + "  ·  " + commit.ShortHash);
        };
        void Display()
        {
            if (result == null || kind.SelectedIndex < 0) return;
            pane.read?.Cancel();
            pane.Status(label);
            list.ItemsSource = kind.SelectedIndex == 0 ? result.Changes.Files.Select(f => new ReviewItem
            {
                Title = $"{f.Status}  ·  {Path.GetFileName(f.Path)}",
                Details = f.OriginalPath == null ? f.Path : f.OriginalPath + "  →  " + f.Path, Data = f
            }).ToArray() : (kind.SelectedIndex == 1 ? result.Left : result.Right).Select(c => new ReviewItem
            {
                Title = c.Subject, Details = $"{c.ShortHash}  ·  {c.Author}  ·  {c.CommitterDate.ToLocalTime():yyyy-MM-dd}", Data = c
            }).ToArray();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            else pane.Status(label + "  ·  " + L.Text("没有匹配的记录"));
        }
        kind.SelectionChanged += (_, _) => Display();
        Task Compare() => pane.LoadAsync(async token =>
        {
            result = null;
            kind.ItemsSource = list.ItemsSource = patch.ItemsSource = null;
            pane.Status(L.Text("正在比较…"));
            var from = left.Text.Trim(); var to = right.Text.Trim();
            var loaded = await repo.BranchDifferenceAsync(from, to, token);
            token.ThrowIfCancellationRequested();
            result = loaded;
            label = $"{from} ({loaded.Changes.LeftHash[..9]})  →  {to} ({loaded.Changes.RightHash[..9]})";
            kind.ItemsSource = new[] { L.Text("更改文件") + "  " + loaded.Changes.Files.Count,
                L.Text("左侧独有提交") + "  " + loaded.Left.Count, L.Text("右侧独有提交") + "  " + loaded.Right.Count };
            kind.SelectedIndex = 0;
        });
        left.QuerySubmitted += async (_, _) => await Compare();
        right.QuerySubmitted += async (_, _) => await Compare();
        var swap = IconButton(L.Text("交换左右版本"), "\uE8AB", async (_, _) =>
        {
            (left.Text, right.Text) = (right.Text, left.Text);
            await Compare();
        });
        pane.Show(Bar(left, swap, right, Action(L.Text("比较"), Compare, true), kind, binary), Columns(list, patch));
        _ = pane.LoadAsync(async token =>
        {
            var state = await repo.SnapshotAsync(token);
            token.ThrowIfCancellationRequested();
            var active = state.Branches.FirstOrDefault(b => b.Current);
            choices = state.Branches.Select(b => b.Name).Prepend("HEAD").ToArray();
            if (right.Text.Length == 0 && left.Text == "HEAD")
            {
                right.Text = active?.Upstream is { Length: > 0 } upstream && choices.Contains(upstream)
                    ? upstream : state.Branches.FirstOrDefault(b => !b.Current)?.Name ?? "";
                if (right.Text.Length > 0) await Compare();
                else pane.Status(L.Text("请选择另一条分支或输入提交哈希。"));
            }
        });
    }
}
