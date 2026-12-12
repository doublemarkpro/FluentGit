using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private string? selectedVersion;
    private string versionTerm = "";
    private TextBox? versionBox;
    private CancellationTokenSource? versionSearch, versionFiles;

    internal void UpdateSearchHint()
    {
        if (versionBox is { } search)
            ToolTipService.SetToolTip(search, search.PlaceholderText + "  ·  " + window.Settings.Shortcuts.GetValueOrDefault("Ctrl+F", "Ctrl+F"));
    }

    internal async Task FocusVersionSearchAsync()
    {
        if (tab != "history") await NavigateAsync("history");
        if (versionBox is not { IsEnabled: true } box) return;
        box.Focus(FocusState.Keyboard);
        box.SelectAll();
    }

    private async Task ShowVersionsAsync(RepositorySnapshot snapshot, int id, string? revision)
    {
        var layout = Columns();
        var left = new Grid();
        H.Rows(left, H.Auto, H.Auto, H.Star(), H.Auto);
        var header = Bar();
        Place(header, Label(L.Text("版本记录"), 14, Ink, true));
        var recover = ActionButton(L.Text("找回版本"), "\uE7A7", () =>
            selectedVersion is string hash ? RecoverAsync(hash) : Task.CompletedTask, true);
        recover.IsEnabled = false;
        Place(header, recover, column: 2);
        Place(left, header);
        if (receipt != null) versionTerm = "";
        var search = versionBox = new TextBox
        {
            Text = versionTerm,
            PlaceholderText = L.Text("搜索说明、作者、路径或哈希"),
            Margin = new(9, 7, 9, 2),
            IsEnabled = false
        };
        Chrome.Name(search, L.Text("搜索版本"));
        UpdateSearchHint();
        Place(left, search, 1);
        var list = new StackPanel { Spacing = 4 };
        var more = new Button { Content = L.Text("加载更多"), Margin = new(6, 2, 6, 4), Visibility = Visibility.Collapsed };
        var progress = Hint("");
        progress.Visibility = Visibility.Collapsed;
        var results = new StackPanel { Spacing = 4, Padding = new(5, 5, 14, 5), Children = { list, progress, more } };
        var scroll = new ScrollViewer { Content = results };
        Place(left, scroll, 2);
        var footer = Bar();
        footer.BorderThickness = new(0, 1, 0, 0);
        Place(footer, Icon(BranchGlyph, 14));
        Place(footer, Label(snapshot.Branch, 13), column: 1);
        Place(footer, ActionButton(L.Text("返回改动"), "", () => NavigateAsync("changes"), true), column: 2);
        Place(left, footer, 3);
        Place(layout, H.Card(left));

        var right = new Grid { RowSpacing = 8 };
        H.Rows(right, H.Auto, H.Star(), H.Star(1.5), H.Auto);
        if (receipt != null)
        {
            var saved = Bar();
            Place(saved, Icon("\uE73E", 16, Green));
            Place(saved, Label(receipt, 14, Ink, true), column: 1);
            Place(right, H.Card(saved));
        }
        var info = new Border();
        var diff = new Border();
        Place(right, H.Card(info), 1);
        Place(right, H.Card(diff), 2);
        Place(layout, right, column: 1);
        body.Child = layout;
        if (!snapshot.HasHead)
        {
            list.Children.Add(Hint(L.Text("保存第一个版本后，可在这里查看记录。")));
            return;
        }
        var head = snapshot.Branches.FirstOrDefault(b => b.Current)?.Hash ?? "HEAD";
        var pending = await repo.LocalVersionsAsync(snapshot, remote);
        if (id != generation) return;
        if (remote is string target)
        {
            var bar = Bar();
            bar.BorderThickness = new(0);
            bar.Padding = new(12, 8, 12, 8);
            Place(bar, Icon("\uE753", 16, Green));
            var destination = target + " / " + GitRepository.UploadBranch(snapshot, target);
            var details = Label(pending?.Count > 0 ? L.Format($"{pending.Count} 个版本待上传") + "  ·  " + destination : destination, 13, Ink, true);
            ToolTipService.SetToolTip(details, destination);
            Place(bar, details, column: 1);
            var upload = new Button
            {
                Content = L.Text("上传版本"),
                IsEnabled = !Blocked(snapshot),
                MinWidth = 116,
                Style = (Style)Application.Current.Resources["AccentButtonStyle"]
            };
            upload.Click += async (_, _) => await mutate(L.Text("上传版本"), () => UploadAsync(snapshot, target));
            Place(bar, upload, column: 2);
            Place(right, H.Card(bar), 3);
        }

        Border? active = null;
        void ClearSelection()
        {
            versionFiles?.Cancel();
            preview?.Cancel();
            recover.IsEnabled = false;
            selectedVersion = null;
            if (active != null) active.Background = null;
            active = null;
            info.Child = diff.Child = null;
        }
        async Task Choose(GitCommit version, Border row)
        {
            if (id != generation) return;
            ClearSelection();
            active = row;
            row.Background = Brush(Tint);
            using var request = new CancellationTokenSource();
            versionFiles = request;
            IReadOnlyList<CommitFile> changed;
            try { changed = await repo.CommitFilesAsync(version.Hash, request.Token); }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!request.IsCancellationRequested) info.Child = Hint(ex.Message);
                return;
            }
            finally { if (versionFiles == request) versionFiles = null; }
            if (request.IsCancellationRequested || id != generation || active != row) return;
            selectedVersion = version.Hash;
            recover.IsEnabled = true;
            var details = new Grid();
            H.Rows(details, H.Auto, H.Star());
            var caption = new StackPanel { Padding = new(12, 9, 12, 8), Spacing = 3 };
            var subject = Label(version.Subject, 14, Ink, true);
            ToolTipService.SetToolTip(subject, (version.Subject + "\n" + version.Body).TrimEnd());
            var title = H.Grid(H.Star(), H.Auto);
            Place(title, subject);
            bool starred = Local.Marks.GetValueOrDefault(version.Hash)?.Starred == true;
            Place(title, IconButton(L.Text("收藏与备注"), starred ? "\uE735" : "\uE734",
                async (_, _) => await EditMarkAsync(version)), column: 1);
            caption.Children.Add(title);
            caption.Children.Add(Label(version.Author + "  ·  " + version.CommitterDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                + "  ·  " + FileCount(changed.Count), 12, Muted));
            Place(details, caption);
            var files = H.List(H.FileTemplate());
            files.ItemsSource = changed.Select(f => new HistoryFileRow(f.Path, f.Status, f.OriginalPath)).ToArray();
            files.SelectionChanged += async (_, _) =>
            {
                if (files.SelectedItem is HistoryFileRow file && active == row && id == generation)
                    await PreviewAsync(diff, file.Path, token => repo.CommitDiffAsync(version.Hash, file.Path, token),
                        file.Mark == "D" || Blocked(snapshot) ? null : ActionButton(L.Text("找回此文件"), "\uE7A7",
                            () => RecoverFileAsync(version.Hash, file.Path), true));
            };
            Place(details, files, 1);
            info.Child = details;
            if (changed.Count == 0) diff.Child = Hint(L.Text("没有可预览的文本差异。"));
            else
            {
                var term = search.Text.Trim().Replace('\\', '/');
                int index = 0;
                for (int i = 0; i < changed.Count && term.Length > 0; i++)
                    if (changed[i].Path.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        changed[i].OriginalPath?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)
                    { index = i; break; }
                files.SelectedIndex = index;
                if (index > 0) files.ScrollIntoView(files.SelectedItem);
            }
        }

        Border Add(GitCommit version, bool outsidePage = false)
        {
            var row = new Border { CornerRadius = new(5) };
            var mark = Local.Marks.GetValueOrDefault(version.Hash);
            if (mark != null)
            {
                row.BorderBrush = Brush(MarkColor(mark));
                row.BorderThickness = new(3, 0, 0, 0);
            }
            var lines = new StackPanel { Spacing = 4, Padding = new(6, 4, 6, 4) };
            var title = H.Grid(H.Star(), H.Auto);
            title.ColumnSpacing = 6;
            Place(title, Label((mark?.Starred == true ? "★  " : "") + version.Subject, 13, Ink, true));
            ToolTipService.SetToolTip(title, version.Subject);
            if (pending != null && !outsidePage)
            {
                bool local = pending.Contains(version.Hash);
                var badge = Label(local ? L.Text("待上传") : L.Text("已在远程"), 11, local ? Green : Muted);
                ToolTipService.SetToolTip(badge, L.Text("上传状态按上次获取的远程记录显示，上传前会重新检查。"));
                Place(title, badge, column: 1);
            }
            lines.Children.Add(title);
            var metadata = Label(version.CommitterDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "  ·  " + version.ShortHash, 12, Muted);
            ToolTipService.SetToolTip(metadata, version.Author + " <" + version.Email + ">\n" + version.Hash);
            lines.Children.Add(metadata);
            if (!string.IsNullOrWhiteSpace(mark?.Note))
            {
                var memo = Label(mark.Note, 12, Ink);
                ToolTipService.SetToolTip(memo, mark.Note);
                lines.Children.Add(memo);
            }
            row.Child = Flat(version.Subject, lines, () => window.RunAsync(L.Text("版本记录"), () => Choose(version, row)));
            list.Children.Add(row);
            return row;
        }

        string? pinned = null;
        int offset = 0;
        async Task Load(bool reset, bool initial = false)
        {
            if (id != generation) return;
            versionSearch?.Cancel();
            using var request = new CancellationTokenSource();
            versionSearch = request;
            var token = request.Token;
            string? preferred = initial ? selectedVersion : null;
            var term = search.Text.Trim();
            if (reset)
            {
                ClearSelection();
                pinned = null;
                offset = 0;
                list.Children.Clear();
                if (scroll.VerticalOffset > 0) scroll.ChangeView(null, 0, null, true);
            }
            more.Visibility = Visibility.Collapsed;
            progress.Text = L.Text("正在读取提交…");
            progress.Visibility = Visibility.Visible;
            try
            {
                if (reset && !initial && term.Length > 0) await Task.Delay(250, token);
                var scanned = new Progress<int>(n =>
                {
                    if (!token.IsCancellationRequested && versionSearch == request)
                        progress.Text = L.Format($"已检索 {n:N0} 条提交");
                });
                var page = await repo.SearchVersionsAsync(head, term, offset, progress: scanned, token: token);
                if (id != generation || token.IsCancellationRequested) return;
                head = page.Head;
                GitCommit? focus = reset ? page.Versions.FirstOrDefault(c => c.Hash == preferred) : null;
                if (initial && focus == null && revision != null)
                    focus = (await repo.HistoryAsync(revision, take: 1, cancellationToken: token)).FirstOrDefault();
                if (id != generation || token.IsCancellationRequested) return;
                progress.Visibility = Visibility.Collapsed;
                Border? selection = null;
                if (reset)
                {
                    focus ??= page.Versions.FirstOrDefault();
                    if (focus != null && page.Versions.All(c => c.Hash != focus.Hash))
                    {
                        pinned = focus.Hash;
                        selection = Add(focus, true);
                    }
                }
                foreach (var version in page.Versions)
                {
                    if (version.Hash == pinned) continue;
                    var row = Add(version);
                    if (version.Hash == focus?.Hash) selection = row;
                }
                if (page.NextOffset is int next)
                {
                    offset = next;
                    more.Content = L.Text("加载更多");
                    more.Visibility = Visibility.Visible;
                }
                if (selection != null && focus != null) await Choose(focus, selection);
                else if (reset)
                {
                    list.Children.Add(Hint(L.Text("没有匹配的版本")));
                    var clear = new Button { Content = L.Text("清除搜索"), Margin = new(10, 0, 0, 0) };
                    clear.Click += (_, _) => search.Text = "";
                    list.Children.Add(clear);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (id != generation || token.IsCancellationRequested) return;
                progress.Text = ex.Message;
                progress.Visibility = Visibility.Visible;
                more.Content = L.Text("重试");
                more.Visibility = Visibility.Visible;
            }
            finally { if (versionSearch == request) versionSearch = null; }
        }
        more.Click += async (_, _) => await Load(offset == 0);
        search.TextChanged += async (_, _) =>
        {
            if (id != generation || search.Text == versionTerm) return;
            versionTerm = search.Text;
            await Load(true);
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || search.Text.Length == 0) return;
            search.Text = "";
            e.Handled = true;
        };
        search.IsEnabled = true;
        await Load(true, initial: true);
    }
}
