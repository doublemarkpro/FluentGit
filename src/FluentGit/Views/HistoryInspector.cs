using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private readonly TextBlock _subject = Text("", 15, true);
    private readonly TextBlock _byline = Text("", 12, foreground: Muted);
    private readonly TextBlock _fileTitle = Text(L.Text("文件差异"), 12, true, Muted);
    private readonly TextBlock _filesLabel = Text(L.Text("更改文件"), 12, true, Muted);
    private readonly TextBlock _inspectEmpty = Text(L.Text("选择一条提交以查看详情"), 14, foreground: Muted);
    private readonly TextBlock _diffEmpty = Text("", 13, foreground: Muted);
    private readonly ListView _files = List(FileTemplate());
    private readonly ListView _diff = List(DiffTemplate(false));
    private readonly Button _fileMenu = Icon("\uE712", L.Text("文件操作"));
    private readonly Button _layout = Icon("\uE8A9", L.Text("切换统一或并排差异"));
    private readonly Button _commitInfo = Icon("\uE946", L.Text("完整提交信息"));
    private readonly Button _commitActions = Icon("\uE712", L.Text("提交操作"));
    private GitComparison? _comparison;
    private readonly Grid _inspector = new();
    private readonly Grid _preview = new();
    private bool _split, _blame;
    private string? _patch;
    private PatchIndex? _patchIndex;
    private int _patchPage;
    private readonly StackPanel _paging = new() { Orientation = Orientation.Horizontal, Spacing = 4,
        HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly Button _previousPage = Icon("\uE76B", L.Text("上一段差异"));
    private readonly Button _nextPage = Icon("\uE76C", L.Text("下一段差异"));
    private readonly TextBlock _pageRange = Text("", 12, foreground: Muted);
    private int _currentHunk = -1;
    private HistoryFileRow? SelectedFile => _files.SelectedItem as HistoryFileRow;
    public event Action<string>? BrowseTreeRequested;

    private Border BuildInspector()
    {
        var outer = new Grid();
        Rows(_inspector, Auto, Star());
        var top = Grid(Star(), Auto, Auto, Auto);
        top.Padding = new Thickness(12, 8, 8, 8);
        top.ColumnSpacing = 4;
        var caption = new StackPanel { Spacing = 2 };
        caption.Children.Add(_subject);
        caption.Children.Add(_byline);
        Put(top, caption);
        _commitInfo.Click += async (_, _) => await CommitInfoAsync();
        _firmwareToggle.Click += (_, _) =>
        {
            if (Selected is { } commit) DisplayFirmware(commit, _firmwarePane.Visibility != Visibility.Visible);
        };
        Put(top, _firmwareToggle, col: 1);
        Put(top, _commitInfo, col: 2);
        _commitActions.Click += (_, _) => CommitMenu()?.ShowAt(_commitActions);
        Put(top, _commitActions, col: 3);
        Put(_inspector, top);

        var body = Grid(Star(0.30), Auto, Star(0.70));
        var filesColumn = body.ColumnDefinitions[0];
        var diffColumn = body.ColumnDefinitions[2];
        _inspectorFiles = filesColumn;
        _inspectorDiff = diffColumn;
        var left = new Grid();
        Rows(left, new GridLength(36), Star());
        _filesLabel.Margin = new Thickness(10, 0, 2, 0);
        Put(left, _filesLabel);
        _files.SelectionChanged += async (_, _) => { _blame = false; await SelectFileAsync(); };
        _files.RightTapped += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject o || ItemAt(o, _files) is not ListViewItem i) return;
            _files.SelectedItem = _files.ItemFromContainer(i);
            if (SelectedFile != null)
                MakeFileMenu().ShowAt(_files, new FlyoutShowOptions { Position = e.GetPosition(_files) });
            e.Handled = true;
        };
        Put(left, _files, row: 1);
        Put(body, left);
        var divider = new PaneDivider(body, true, L.Text("调整文件列表与差异宽度"), () => filesColumn.ActualWidth, width =>
        {
            double available = filesColumn.ActualWidth + diffColumn.ActualWidth;
            if (available <= 0) return;
            double fraction = Math.Clamp(width, filesColumn.MinWidth, Math.Max(filesColumn.MinWidth, available - diffColumn.MinWidth)) / available;
            filesColumn.Width = Star(fraction);
            diffColumn.Width = Star(1 - fraction);
        });
        _inspectorDivider = divider;
        body.SizeChanged += (_, e) =>
        {
            double available = Math.Max(0, e.NewSize.Width - divider.Width);
            filesColumn.MinWidth = Math.Min(140, available * .30);
            diffColumn.MinWidth = Math.Min(190, available * .50);
        };
        Put(body, new Border { Width = 1, Background = Stroke, HorizontalAlignment = HorizontalAlignment.Center }, col: 1);
        Put(body, divider, col: 1);

        var right = new Grid();
        Rows(right, new GridLength(36), Star(), Auto);
        var fileHeading = Grid(Star(), Auto, Auto);
        fileHeading.Padding = new Thickness(10, 0, 4, 0);
        fileHeading.Background = HistoryVisuals.Canvas;
        Put(fileHeading, _fileTitle);
        _layout.Click += async (_, _) =>
        {
            if (_fileRead == null || _patch == null) return;
            _split = !_split;
            var token = _fileRead.Token;
            try { await BindPatchAsync(_patch, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) ShowDiffMessage(ex.Message); }
        };
        Put(fileHeading, _layout, col: 1);
        _fileMenu.Click += (_, _) => MakeFileMenu().ShowAt(_fileMenu);
        Put(fileHeading, _fileMenu, col: 2);
        Put(right, fileHeading);
        Put(_preview, _diff);
        _diff.SelectionMode = ListViewSelectionMode.Extended;
        _diff.RightTapped += (_, e) =>
        {
            if (Selected == null || _patch == null || e.OriginalSource is not DependencyObject source || ItemAt(source, _diff) is not ListViewItem row) return;
            var item = _diff.ItemFromContainer(row);
            if (!_diff.SelectedItems.Contains(item)) { _diff.SelectedItems.Clear(); _diff.SelectedItems.Add(item); }
            var menu = new MenuFlyout();
            MenuItem(menu, L.Text("追踪所选行的历史…"), () => TrackDiffLinesAsync(false));
            MenuItem(menu, L.Text("追踪所在区块的历史…"), () => TrackDiffLinesAsync(true));
            menu.ShowAt(_diff, new FlyoutShowOptions { Position = e.GetPosition(_diff) });
            e.Handled = true;
        };
        EnableInlineHighlights(_diff);
        Shortcut(_preview, Windows.System.VirtualKey.Down, Windows.System.VirtualKeyModifiers.Control, () => MoveHunkAsync(1));
        Shortcut(_preview, Windows.System.VirtualKey.Up, Windows.System.VirtualKeyModifiers.Control, () => MoveHunkAsync(-1));
        _diffEmpty.TextWrapping = TextWrapping.Wrap;
        _diffEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _diffEmpty.Margin = new Thickness(12);
        Put(_preview, _diffEmpty);
        Put(right, _preview, row: 1);
        _previousPage.Click += (_, _) => ShowPatchPage(_patchPage - 1);
        _nextPage.Click += (_, _) => ShowPatchPage(_patchPage + 1);
        _paging.Children.Add(_previousPage);
        _paging.Children.Add(_pageRange);
        _paging.Children.Add(_nextPage);
        Put(right, _paging, row: 2);
        Put(body, right, col: 2);
        _changesPane.Child = body;
        Put(_inspector, _changesPane, row: 1);
        Put(_inspector, _firmwarePane, row: 1);
        Put(outer, _inspector);
        _inspectEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        Put(outer, _inspectEmpty);
        _inspector.Visibility = Visibility.Collapsed;
        return Card(outer);
    }

    private async Task SelectCommitAsync()
    {
        var token = Renew(ref _detailRead, _outerToken);
        _fileRead?.Cancel();
        _comparison = null;
        _files.ItemsSource = null;
        var comparing = _selection.Count == 2;
        var show = _selection.Count is 1 or 2;
        _inspectEmpty.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _inspector.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _inspectEmpty.Text = _selection.Count > 2 ? L.Text("保留两条提交以比较差异") : L.Text("选择一条提交以查看详情");
        if (!show || _repository is not { } repo) return;
        var commit = _selection[0].Commit;
        _firmwareToggle.Visibility = !comparing && AttachFirmware != null && !IsStash(commit) ? Visibility.Visible : Visibility.Collapsed;
        DisplayFirmware(commit, false);
        var target = comparing ? _selection[1].Commit : null;
        _commitInfo.Visibility = _commitActions.Visibility = comparing ? Visibility.Collapsed : Visibility.Visible;
        _subject.Text = target == null ? commit.Subject : L.Format($"比较提交  {commit.ShortHash} → {target.ShortHash}");
        _byline.Text = target == null ? $"{commit.Author}   ·   {commit.Date.ToLocalTime():yyyy-MM-dd HH:mm}   ·   {commit.ShortHash}"
            : $"{commit.Subject}   →   {target.Subject}";
        ToolTipService.SetToolTip(_subject, _subject.Text);
        ToolTipService.SetToolTip(_byline, _byline.Text);
        _filesLabel.Text = L.Text("更改文件");
        ShowDiffMessage(L.Text("正在读取文件…"));
        try
        {
            IReadOnlyList<CommitFile> changes;
            if (target != null)
            {
                var comparison = await repo.CompareAsync(commit.Hash, target.Hash, token);
                token.ThrowIfCancellationRequested();
                _comparison = comparison;
                changes = comparison.Files;
            }
            else changes = IsStash(commit) ? await repo.StashFilesAsync(commit.Hash, token) : await repo.CommitFilesAsync(commit.Hash, token);
            token.ThrowIfCancellationRequested();
            var folder = _directoryScope && !string.IsNullOrEmpty(_fileScope) ? _fileScope.TrimEnd('/') + "/" : null;
            var files = changes.Where(x => folder == null || x.Path.StartsWith(folder, StringComparison.Ordinal) ||
                x.OriginalPath?.StartsWith(folder, StringComparison.Ordinal) == true).Select(x => new HistoryFileRow(x.Path, x.Status, x.OriginalPath)).ToList();
            _filesLabel.Text = L.Format($"更改文件  {files.Count}");
            _files.ItemsSource = files;
            _files.SelectedItem = files.Find(f => f.Path == _fileScope) ?? files.FirstOrDefault();
            if (files.Count == 0) await SelectFileAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ShowDiffMessage(ex.Message); }
    }

    private async Task SelectFileAsync()
    {
        var token = Renew(ref _fileRead, _detailRead?.Token ?? _outerToken);
        var file = SelectedFile;
        _patch = null;
        _currentHunk = -1;
        _fileMenu.IsEnabled = file != null;
        _layout.IsEnabled = false;
        _fileTitle.Text = file == null ? L.Text("文件差异") : (_blame ? L.Text("逐行追溯  ·  ") : "") + file.Path;
        ToolTipService.SetToolTip(_fileTitle, file?.Path ?? L.Text("文件差异"));
        var comparison = _comparison;
        if (comparison != null && file?.OriginalPath is { } original)
        {
            _fileTitle.Text = $"{original} → {file.Path}";
            ToolTipService.SetToolTip(_fileTitle, _fileTitle.Text);
        }
        ShowDiffMessage(file != null ? L.Text("正在读取…") : comparison != null ? L.Text("所选范围没有文件差异") : L.Text("这条提交没有文件改动"));
        if (file == null || _repository is not { } repo) return;
        try
        {
            if (comparison != null)
            {
                if (ImageComparisonView.Supports(file.Path) || ImageComparisonView.Supports(file.OriginalPath))
                    await ShowImagesAsync(repo, comparison.LeftHash, file, comparison.RightHash, token);
                else
                    await ShowPatchAsync(repo.ComparisonDiffAsync(comparison, new(file.Path, file.Status, file.OriginalPath), token), token);
                return;
            }
            if (Selected is not { } commit) return;
            var version = IsStash(commit) ? await repo.StashFileRevisionAsync(commit.Hash, file.Path, token) : commit.Hash;
            token.ThrowIfCancellationRequested();
            if (_blame)
            {
                var revision = file.Mark == "D" ? commit.Parents.FirstOrDefault() : version;
                if (revision == null) { ShowDiffMessage(L.Text("此版本没有可追溯的文件")); return; }
                var text = await repo.BlameAsync(file.Path, revision, token);
                token.ThrowIfCancellationRequested();
                _diff.ItemTemplate = DiffTemplate(false);
                _diff.ItemsSource = text.TrimEnd('\n', '\r').Split('\n').Select(line => new HistoryDiffRow { Text = line.TrimEnd('\r') }).ToList();
                _diffEmpty.Visibility = Visibility.Collapsed;
            }
            else if (ImageComparisonView.Supports(file.Path) || ImageComparisonView.Supports(file.OriginalPath))
            {
                await ShowImagesAsync(repo, commit.Parents.FirstOrDefault(), file, version, token);
            }
            else
            {
                await ShowPatchAsync(repo.CommitDiffAsync(version, file.Path, token), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ShowDiffMessage(ex.Message); }
    }

    private async Task ShowPatchAsync(Task<string> read, CancellationToken token)
    {
        var patch = await read;
        token.ThrowIfCancellationRequested();
        _patch = patch;
        await BindPatchAsync(patch, token);
    }

    private async Task BindPatchAsync(string patch, CancellationToken token)
    {
        _layout.IsEnabled = false;
        var split = _split;
        var index = await Task.Run(() => new PatchIndex(patch, split, token: token), token);
        token.ThrowIfCancellationRequested();
        if (index.Count == 0) { ShowDiffMessage(L.Text("无文本差异")); return; }
        _patchIndex = index;
        _currentHunk = -1;
        _diff.ItemTemplate = DiffTemplate(_split);
        ShowPatchPage(0);
        _diffEmpty.Visibility = Visibility.Collapsed;
        _layout.IsEnabled = true;
        ToolTipService.SetToolTip(_layout, _split ? L.Text("切换到统一差异") : L.Text("切换到并排差异"));
    }

    private void ShowPatchPage(int page)
    {
        if (_patchIndex is not { } index || page < 0 || page * PatchIndex.PageSize >= index.Count) return;
        _patchPage = page;
        int start = page * PatchIndex.PageSize;
        var rows = HistoryDiff.ReadRows(index, start, PatchIndex.PageSize);
        _diff.ItemsSource = rows;
        _paging.Visibility = index.Count > PatchIndex.PageSize ? Visibility.Visible : Visibility.Collapsed;
        _previousPage.IsEnabled = start > 0;
        _nextPage.IsEnabled = start + rows.Count < index.Count;
        _pageRange.Text = $"{start + 1:N0}–{start + rows.Count:N0} / {index.Count:N0}";
        if (index.Count > PatchIndex.PageSize) _diff.ScrollIntoView(rows[0], ScrollIntoViewAlignment.Leading);
    }

    private void ShowDiffMessage(string message)
    {
        _patchIndex = null;
        _paging.Visibility = Visibility.Collapsed;
        if (_images != null) { _preview.Children.Remove(_images); _images = null; }
        _diff.ItemsSource = null;
        _diffEmpty.Text = message;
        _diffEmpty.Visibility = Visibility.Visible;
    }

    private Task MoveHunkAsync(int direction)
    {
        if (_patchIndex?.Hunks is { Count: > 0 } hunks)
        {
            _currentHunk = Math.Clamp(_currentHunk + direction, 0, hunks.Count - 1);
            var row = hunks[_currentHunk];
            if (row / PatchIndex.PageSize != _patchPage) ShowPatchPage(row / PatchIndex.PageSize);
            _diff.ScrollIntoView(_diff.Items[row % PatchIndex.PageSize], ScrollIntoViewAlignment.Leading);
        }
        return Task.CompletedTask;
    }

    private MenuFlyout MakeFileMenu()
    {
        var menu = new MenuFlyout();
        if (_comparison is { } comparison && _repository is { } comparedRepo && SelectedFile is { } comparedFile)
        {
            MenuItem(menu, L.Text("十六进制对比…"), () =>
            {
                ProfessionalPane.Binary(this, comparedRepo, comparison.LeftHash,
                    comparedFile.Mark == "A" ? null : comparedFile.OriginalPath ?? comparedFile.Path,
                    comparison.RightHash, comparedFile.Mark == "D" ? null : comparedFile.Path);
                return Task.CompletedTask;
            });
            MenuItem(menu, L.Text("使用外部差异工具…"), () =>
                ExternalTools.DiffComparisonAsync(comparedRepo, comparison, new(comparedFile.Path, comparedFile.Status, comparedFile.OriginalPath)));
            MenuItem(menu, L.Text("复制文件路径"), () => { Copy(comparedFile.Path); return Task.CompletedTask; });
            if (_patch is { Length: > 0 } comparedPatch)
                MenuItem(menu, L.Text("复制差异"), () => { Copy(comparedPatch); return Task.CompletedTask; });
            return menu;
        }
        if (SelectedFile is not { } file || Selected is not { } commit) return menu;
        MenuItem(menu, L.Text("查看文件历史"), async () =>
        {
            var source = IsStash(commit) && _repository is { } repo ? await repo.StashFileRevisionAsync(commit.Hash, file.Path) : commit.Hash;
            _fileScope = file.Path;
            _directoryScope = false;
            _fileRevision = source;
            _ignoreSearch = true;
            _search.Text = "";
            _ignoreSearch = false;
            await QueryAsync(reset: true);
        });
        MenuItem(menu, _blame ? L.Text("查看文件差异") : L.Text("逐行追溯"), async () => { _blame = !_blame; await SelectFileAsync(); });
        MenuItem(menu, L.Text("复制文件路径"), () => { Copy(file.Path); return Task.CompletedTask; });
        if (_repository is { } repository)
        {
            MenuItem(menu, L.Text("文件时间轴…"), async () =>
                ProfessionalPane.Timeline(this, repository, await SourceAsync(), file.Path));
            MenuItem(menu, L.Text("对此文件运行自定义操作…"), () => RunCustomAsync(repository, commit.Hash, file.Path));
            async Task<string> SourceAsync() => IsStash(commit) ? await repository.StashFileRevisionAsync(commit.Hash, file.Path) : commit.Hash;
            MenuItem(menu, L.Text("在外部编辑器中打开…"), async () =>
            {
                var source = file.Mark == "D" ? commit.Parents.FirstOrDefault() : await SourceAsync();
                if (source != null) await ExternalTools.OpenRevisionAsync(XamlRoot, repository, source, file.Path);
            });
            MenuItem(menu, L.Text("使用外部差异工具…"), async () =>
                await ExternalTools.DiffRevisionAsync(repository, await SourceAsync(), new(file.Path, file.Status, file.OriginalPath)));
        }
        if (_patch is { Length: > 0 } patch)
        {
            MenuItem(menu, L.Text("追踪所选行的历史…"), () => TrackDiffLinesAsync(false));
            MenuItem(menu, L.Text("追踪所在区块的历史…"), () => TrackDiffLinesAsync(true));
            MenuItem(menu, L.Text("下一个区块  Ctrl+↓"), () => MoveHunkAsync(1));
            MenuItem(menu, L.Text("上一个区块  Ctrl+↑"), () => MoveHunkAsync(-1));
            MenuItem(menu, L.Text("复制差异"), () => { Copy(patch); return Task.CompletedTask; });
        }
        return menu;
    }

    private async Task CommitInfoAsync()
    {
        if (Selected is not { } commit) return;
        var lines = new List<string> { commit.Subject, "", L.Format($"提交   {commit.Hash}"), L.Format($"作者   {commit.Author} <{commit.Email}>"),
            L.Format($"创作时间   {commit.Date.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}"),
            L.Format($"提交者   {commit.Committer} <{commit.CommitterEmail}>"), L.Format($"提交时间   {commit.CommitterDate.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}") };
        if (commit.Refs.Length > 0) lines.Add(L.Format($"引用   {commit.Refs}"));
        foreach (var parent in commit.Parents) lines.Add(L.Format($"父级   {parent}"));
        if (commit.Body.Length > 0) { lines.Add(""); lines.Add(commit.Body); }
        var text = new TextBlock { Text = string.Join("\n", lines), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var scroll = new ScrollViewer { Content = text, MaxHeight = Math.Max(180, ActualHeight * 0.62) };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = L.Text("提交信息"), Content = scroll, CloseButtonText = L.Text("关闭"),
            SecondaryButtonText = _standaloneLayout ? "" : L.Text("在独立窗口查看") };
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary) await OpenCommitWindowAsync();
    }
}
