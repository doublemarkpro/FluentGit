using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView : UserControl
{
    private const int PageSize = 150;
    private GitRepository? _repository;
    private string? _revision, _fileScope, _fileRevision;
    private string? _jumpLabel;
    private bool _directoryScope, _includeStashes = true;
    private bool _includeTags = true, _includeReflog, _firstParent, _activeBranchOnly;
    private bool _searchDiff, _foldDefault;
    private readonly HashSet<string> _foldOverrides = new(StringComparer.Ordinal);
    private readonly Button _historyTools = Icon("\uE712", L.Text("历史导航与操作"));
    private readonly Border _detailsCard;
    private CancellationToken _outerToken;
    private CancellationTokenSource? _query, _detailRead, _fileRead;
    private readonly List<GitCommit> _matches = [];
    private HistoryGraph? _graph;
    private List<HistoryGraphRow>? _graphRows;
    private readonly TextBox _search = new() { PlaceholderText = L.Text("搜索说明、作者、路径或哈希"), MinWidth = 100, Width = 230, MinHeight = 32 };
    private readonly ListView _history = List(HistoryTemplate());
    private readonly TextBlock _scope = Text("", 12, foreground: Muted);
    private readonly TextBlock _count = Text("", 12, foreground: Muted);
    private readonly TextBlock _empty = Text(L.Text("尚无提交"), 14, foreground: Muted);
    private readonly Button _more = new() { Content = L.Text("加载更多"), Padding = new Thickness(8, 1, 8, 1), MinHeight = 24 };
    private readonly Button _back = Icon("\uE72B", L.Text("返回分支历史"));
    private readonly TextBlock _title = Text(L.Text("提交历史"), Chrome.WorkspaceTitleSize, true);
    private readonly Border _graphColumn = new() { Child = Chrome.Icon(Chrome.BranchGlyph, 14, Chrome.Green), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly TextBlock _authorColumn = Text(L.Text("作者"), 11, true, Muted);
    private readonly TextBlock _dateColumn = Text(L.Text("日期"), 11, true, Muted);
    private int _readCount;
    private bool _canLoadMore, _isReading, _ignoreSearch;
    private bool? _showAuthor, _showDate;
    // SelectionChanged preserves click order even when the graph is sorted newest first.
    private readonly List<HistoryGraphRow> _selection = [];
    private bool _restoringSelection;
    private GitCommit? Selected => _selection.Count == 1 ? _selection[0].Commit : null;
    private string[] SelectionHashes() => _selection.Select(row => row.Commit.Hash).ToArray();

    public HistoryView()
    {
        var page = new Grid { Padding = Chrome.WorkspacePadding, RowSpacing = Chrome.WorkspaceRowSpacing };
        Rows(page, Auto, Star());
        var heading = Grid(Auto, Star(), Auto, Auto, Auto);
        UiText.BindHeaderHeight(heading);
        _back.Visibility = Visibility.Collapsed;
        _back.Click += async (_, _) => { _firmwareOnly = false; _fileScope = _fileRevision = _jumpLabel = null; _directoryScope = false; await QueryAsync(reset: true); };
        Put(heading, _back);
        var titles = Grid(Auto, Star());
        titles.ColumnSpacing = 9; titles.Margin = new(0, 0, 8, 0);
        Put(titles, _title); Put(titles, _scope, col: 1);
        Put(heading, titles, col: 1);
        _search.VerticalAlignment = VerticalAlignment.Center;
        _search.Margin = new Thickness(0, 0, 8, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, L.Text("搜索提交"));
        _search.TextChanged += async (_, _) => { if (!_ignoreSearch) await QueryAsync(reset: true, debounce: true); };
        Put(heading, _search, col: 2);
        _historyTools.Click += (_, _) => NavigationMenu().ShowAt(_historyTools);
        Put(heading, _orientationButton, col: 3);
        Put(heading, _historyTools, col: 4);
        Put(page, heading);

        var panel = new Grid();
        Rows(panel, Auto, Star(), Auto);
        var columns = Grid(Auto, Star(), Auto, Auto, Auto);
        columns.ColumnSpacing = 8;
        _graphColumn.Width = 20;
        ((FrameworkElement)_graphColumn.Child).HorizontalAlignment = HorizontalAlignment.Left;
        Chrome.Name(_graphColumn, L.Text("提交拓扑"));
        ToolTipService.SetToolTip(_graphColumn, L.Text("提交拓扑：圆点表示提交，连线表示父子关系。"));
        UiText.SetColumnWidth(_authorColumn, 88);
        UiText.SetColumnWidth(_dateColumn, 40);
        UiText.SetColumnWidth(_hashColumn, 76);
        Put(columns, _graphColumn);
        Put(columns, Text(L.Text("提交说明"), 11, true, Muted), col: 1);
        Put(columns, _authorColumn, col: 2);
        Put(columns, _hashColumn, col: 3);
        Put(columns, _dateColumn, col: 4);
        var header = new Border { Background = HistoryVisuals.Canvas, BorderBrush = Stroke, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 7, 12, 7), Child = columns };
        Put(panel, header);
        _history.SelectionMode = ListViewSelectionMode.Extended;
        _history.IsMultiSelectCheckBoxEnabled = false;
        foreach (var key in new[] { "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed" })
            _history.Resources[key] = Chrome.Brush(Chrome.Tint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_history, L.Text("按住 Ctrl 再选一条提交以比较两个版本"));
        ToolTipService.SetToolTip(header, L.Text("按住 Ctrl 再选一条提交以比较两个版本"));
        _history.SelectionChanged += async (_, e) =>
        {
            foreach (var row in e.RemovedItems.OfType<HistoryGraphRow>()) _selection.Remove(row);
            _selection.AddRange(e.AddedItems.OfType<HistoryGraphRow>());
            if (_restoringSelection) return;
            if (_selection.Count == 2) ShowInspector(true);
            await SelectCommitAsync();
        };
        Shortcut(_history, Windows.System.VirtualKey.Space, Windows.System.VirtualKeyModifiers.None, CommitInfoAsync);
        Shortcut(_history, Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.None, () => SetFolded(true));
        Shortcut(_history, Windows.System.VirtualKey.Right, Windows.System.VirtualKeyModifiers.None, () => SetFolded(false));
        Shortcut(this, Windows.System.VirtualKey.G, Windows.System.VirtualKeyModifiers.Control, JumpDialogAsync);
        _history.RightTapped += (_, args) =>
        {
            if (args.OriginalSource is not DependencyObject origin || ItemAt(origin, _history) is not ListViewItem item) return;
            if (_history.ItemFromContainer(item) is not HistoryGraphRow row) return;
            SelectOnly(row);
            var menu = CommitMenu();
            if (menu != null) menu.ShowAt(_history, new FlyoutShowOptions { Position = args.GetPosition(_history) });
            args.Handled = true;
        };
        Put(panel, _history, row: 1);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.Margin = new Thickness(16);
        Put(panel, _empty, row: 1);
        var footer = Grid(Star(), Auto);
        footer.Padding = new Thickness(12, 3, 8, 3);
        Put(footer, _count);
        _more.FontSize = 12;
        _more.Visibility = Visibility.Collapsed;
        _more.Click += async (_, _) => await QueryAsync(reset: false);
        Put(footer, _more, col: 1);
        Put(panel, new Border { Child = footer, BorderBrush = Stroke, BorderThickness = new Thickness(0, 1, 0, 0), MinHeight = 28 }, row: 2);
        _historyCard = Card(panel);
        _detailsCard = BuildInspector();
        Rows(_panes, Star(), Auto, Star());
        Put(_panes, _historyCard);
        Put(_panes, _detailsCard, row: 2);
        _horizontalDivider = new PaneDivider(_panes, false, L.Text("调整历史与详情高度"),
            () => _historyCard.ActualHeight, size => ResizeHistory(size, false));
        _verticalDivider = new PaneDivider(_panes, true, L.Text("调整历史与详情宽度"),
            () => _historyCard.ActualWidth, size => ResizeHistory(size, true));
        Put(_panes, _horizontalDivider, row: 1);
        Put(_panes, _verticalDivider, col: 1);
        Put(page, _panes, row: 1);
        _orientationButton.Click += async (_, _) =>
        {
            _verticalLayout = !_verticalLayout;
            ApplyPaneLayout();
            await GuardAsync(SaveGraphDisplayAsync);
        };
        ApplyPaneLayout();
        Content = page;

        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;
            _search.Width = e.NewSize.Width < 400 ? 108 : e.NewSize.Width < 600 ? 160 : 230;
        };
        _historyCard.SizeChanged += (_, _) => UpdateHistoryColumns();
    }

    public event EventHandler? RepositoryChanged;
    public void FocusSearch() { _search.Focus(FocusState.Programmatic); _search.SelectAll(); }

    public async Task LoadAsync(GitRepository repository, string? revision = null, CancellationToken cancellationToken = default)
    {
        var sameScope = _repository?.Root == repository.Root && revision == _revision;
        if (!sameScope)
        {
            _fileScope = _fileRevision = _jumpLabel = null;
            _directoryScope = false;
            _ignoreSearch = true;
            _search.Text = "";
            _ignoreSearch = false;
        }
        _outerToken = cancellationToken;
        _repository = repository;
        _revision = revision;
        await LoadGraphDisplayAsync(repository, cancellationToken);
        if (_repository != repository) return;
        await QueryAsync(reset: true, keepExtent: sameScope);
    }

    private async Task QueryAsync(bool reset, bool debounce = false, bool keepExtent = false)
    {
        if (_repository is not { } repo || (!reset && (_isReading || !_canLoadMore))) return;
        if (_standaloneLayout) SetStandaloneLayout(false);
        var selected = SelectionHashes();
        var previousCount = _matches.Count;
        var token = Renew(ref _query, _outerToken);
        // While refreshing the same scope, keep a coherent graph available for folding,
        // selecting and comparing commits until the replacement pages are complete.
        bool retainingRows = reset && keepExtent && _history.Items.Count != 0;
        List<GitCommit> matches = retainingRows ? [] : _matches;
        if (reset)
        {
            matches.Clear();
            _readCount = 0;
            _canLoadMore = true;
            if (!retainingRows)
            {
                _history.ItemsSource = null;
                _empty.Text = L.Text("正在读取提交…");
                _empty.Visibility = Visibility.Visible;
            }
        }
        _isReading = true;
        _more.Visibility = Visibility.Collapsed;
        _count.Text = L.Text("正在读取…");
        _title.Text = _fileScope is null ? L.Text("提交历史") : _directoryScope ? L.Text("目录历史") : L.Text("文件历史");
        _scope.Text = _fileScope ?? _jumpLabel ?? (_activeBranchOnly ? L.Text("当前分支") : _revision ?? "");
        if (_firmwareOnly) _scope.Text = (L.Text("固件") + "  " + _scope.Text).Trim();
        _scope.Visibility = _scope.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(_scope, _scope.Text);
        ToolTipService.SetToolTip(_title, _scope.Text.Length == 0 ? L.Text("全部引用") : null);
        _back.Visibility = !_firmwareOnly && _fileScope is null && _jumpLabel is null ? Visibility.Collapsed : Visibility.Visible;
        var term = _search.Text.Trim();
        var target = keepExtent ? Math.Max(PageSize, previousCount) : matches.Count + PageSize;
        try
        {
            if (debounce) await Task.Delay(240, token);
            if (reset) await ReadFirmwareAsync(repo, token);
            var hiddenRefs = await repo.HiddenGraphRefsAsync(token);
            token.ThrowIfCancellationRequested();
            while (_canLoadMore && matches.Count < target)
            {
                if (_firmwareOnly && _firmware.Count == 0) { _canLoadMore = false; break; }
                var batch = (_firmwareOnly || term.Length > 0) && _readCount > 0 && matches.Count == previousCount ? PageSize * 12 : PageSize;
                var scope = _fileRevision ?? (_activeBranchOnly ? "HEAD" : _revision);
                var page = await repo.HistoryAsync(scope, _readCount, batch, _fileScope, token, _directoryScope, _includeStashes,
                    _includeTags, _includeReflog, _firstParent, hiddenRefs, cachePage: _readCount < PageSize * 12 || _fileScope != null);
                token.ThrowIfCancellationRequested();
                var metadata = page.Where(c => (!_searchDiff || term.Length == 0) && Matches(c, term)).Select(c => c.Hash).ToHashSet();
                var other = page.Where(c => !metadata.Contains(c.Hash));
                var paths = _searchDiff ? await repo.FindChangedTextAsync(other, term, _fileScope, token) : await repo.FindPathMatchesAsync(other, term, token);
                token.ThrowIfCancellationRequested();
                _readCount += page.Count;
                _canLoadMore = page.Count == batch;
                matches.AddRange(page.Where(c => (!_firmwareOnly || _firmware.ContainsKey(c.Hash)) &&
                    (metadata.Contains(c.Hash) || paths.Contains(c.Hash))));
                if (_firmwareOnly && matches.Count >= _firmware.Count) _canLoadMore = false;
                if (term.Length > 0) _count.Text = L.Format($"已检索 {_readCount:N0} 条提交");
            }
            if (retainingRows)
            {
                _matches.Clear();
                _matches.AddRange(matches);
            }
            ShowRows(reset && !retainingRows ? selected : SelectionHashes(), append: !reset);
            if (!reset && previousCount < _history.Items.Count)
                _history.ScrollIntoView(_history.Items[previousCount], ScrollIntoViewAlignment.Leading);
            else if (keepExtent && _history.SelectedItem != null)
                _history.ScrollIntoView(_history.SelectedItem);
            _empty.Text = _firmwareOnly ? L.Text("没有匹配的固件记录。") : term.Length > 0 ? L.Text("没有匹配的提交") : L.Text("尚无提交");
            _empty.Visibility = _matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _more.Visibility = _canLoadMore ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                _count.Text = L.Text("读取历史失败");
                _matches.Clear();
                _history.ItemsSource = null;
                _empty.Text = ex.Message;
                _empty.Visibility = Visibility.Visible;
            }
        }
        finally { if (!token.IsCancellationRequested) _isReading = false; }
    }

    private static bool Matches(GitCommit commit, string term) => term.Length == 0 ||
        new[] { commit.Subject, commit.Body, commit.Hash, commit.Author, commit.Email, commit.Refs }
            .Any(value => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private void SelectOnly(HistoryGraphRow row)
    {
        if (_selection.Count == 1 && _selection[0] == row) return;
        _history.SelectedItems.Clear();
        _history.SelectedItems.Add(row);
    }

    private void ShowRows(IReadOnlyList<string> selection, bool append = false)
    {
        var filtered = _firmwareOnly || _search.Text.Trim().Length > 0 || _fileScope != null;
        IReadOnlyList<GitCommit> commits = !filtered && !_firstParent && (_foldDefault || _foldOverrides.Count > 0)
            ? CommitGraphFold.Visible(_matches, Folded) : _matches;
        // Carry the pending graph lanes across pages. Folding may rewrite earlier rows.
        var reuse = append && _graph != null && _graphRows is { Count: > 0 } prior &&
            ReferenceEquals(commits, _matches) && prior.Count <= commits.Count && ReferenceEquals(prior[^1].Commit, commits[prior.Count - 1]);
        var graph = reuse ? _graph! : new HistoryGraph();
        var rows = reuse ? new List<HistoryGraphRow>(_graphRows!) : [];
        for (int i = rows.Count; i < commits.Count; i++)
        {
            var c = commits[i];
            var row = graph.Add(c, filtered, _firstParent, !filtered && !_firstParent && Folded(c));
            row.FirmwareCount = _firmware.GetValueOrDefault(c.Hash)?.Sum(e => e.Manifest.Artifacts.Length) ?? 0;
            rows.Add(row);
        }
        _graph = graph;
        _graphRows = rows;
        _count.Text = rows.Count < _matches.Count ? L.Format($"{rows.Count:N0} 条可见提交 · {_matches.Count - rows.Count:N0} 条已收起") :
            _search.Text.Trim().Length == 0 ? L.Format($"{rows.Count:N0} 条提交") : L.Format($"{rows.Count:N0} 条匹配");
        var width = rows.Count > 0 ? rows.Max(row => row.LaneWidth) : 20;
        _graphColumn.Width = width;
        foreach (var row in rows)
        {
            row.GraphWidth = width;
            row.SetColumns(_authorColumn.Visibility, _dateColumn.Visibility, _verticalLayout);
        }
        var selectedHashes = selection.ToHashSet();
        var selectedRows = rows.Where(row => selectedHashes.Contains(row.Commit.Hash)).ToLookup(row => row.Commit.Hash);
        _restoringSelection = true;
        try
        {
            _history.SelectedItems.Clear();
            _history.ItemsSource = rows;
            foreach (var hash in selection)
                if (selectedRows[hash].FirstOrDefault() is { } row) _history.SelectedItems.Add(row);
            if (_history.SelectedItems.Count == 0 && rows.Count > 0) _history.SelectedItems.Add(rows[0]);
        }
        finally { _restoringSelection = false; }
        _ = SelectCommitAsync();
    }

    private static CancellationToken Renew(ref CancellationTokenSource? source, CancellationToken parent)
    {
        source?.Cancel();
        source?.Dispose();
        source = CancellationTokenSource.CreateLinkedTokenSource(parent);
        return source.Token;
    }

    private MenuFlyout? CommitMenu()
    {
        if (Selected is not { } c || _repository is not { } repo) return null;
        var menu = new MenuFlyout();
        MenuItem(menu, L.Text("复制提交哈希"), () => { Copy(c.Hash); return Task.CompletedTask; });
        MenuItem(menu, L.Text("复制提交说明"), () => { Copy(c.Subject + (c.Body.Length == 0 ? "" : "\n\n" + c.Body)); return Task.CompletedTask; });
        MenuItem(menu, L.Text("查看提交详情"), CommitInfoAsync);
        if (AttachFirmware != null && !IsStash(c))
        {
            MenuItem(menu, L.Text("关联已有固件…"), () => AttachAsync(c));
            MenuItem(menu, L.Text("查看关联固件"), () =>
            {
                ShowInspector(true);
                DisplayFirmware(c, true);
                return Task.CompletedTask;
            });
        }
        if (!_standaloneLayout) MenuItem(menu, L.Text("在独立窗口查看此提交"), OpenCommitWindowAsync);
        if (c.Parents.Count > 1 && !_firstParent && _fileScope == null && _search.Text.Trim().Length == 0)
            MenuItem(menu, Folded(c) ? L.Text("展开此合并  →") : L.Text("收起此合并  ←"), () => SetFolded(!Folded(c)));
        MenuItem(menu, L.Text("与 HEAD 比较…"), () => new CompareDialog(XamlRoot, repo, c.Hash, "HEAD").ShowAsync());
        MenuItem(menu, L.Text("运行自定义操作…"), () => RunCustomAsync(repo, c.Hash));
        if (!IsStash(c) && c.Parents.Count < 2)
            MenuItem(menu, L.Text("提交另存为补丁…"), async () => await ChangesPatchDialog.SaveAsync(XamlRoot, await repo.ExportCommitPatchAsync(c.Hash), c.ShortHash + ".patch"));
        if (BrowseTreeRequested != null)
            MenuItem(menu, L.Text("浏览此提交的文件树"), () => { BrowseTreeRequested.Invoke(c.Hash); return Task.CompletedTask; });
        menu.Items.Add(new MenuFlyoutSeparator());
        MenuItem(menu, L.Text("在此新建分支…"), () => MutateAsync(repo, c, L.Text("新建分支"), name => repo.CreateBranchAsync(name, c.Hash), L.Text("分支名称")));
        MenuItem(menu, L.Text("创建标签…"), () => MutateAsync(repo, c, L.Text("创建标签"), name => repo.CreateTagAsync(name, c.Hash), L.Text("标签名称")));
        if (repo.IsBare) return menu;
        MenuItem(menu, L.Text("检出此提交…"), () => MutateAsync(repo, c, L.Text("检出此提交"), _ => repo.CheckoutAsync(c.Hash)));
        MenuItem(menu, L.Text("重置到此提交…"), () => ResetDialogAsync(repo, c));
        if (IsStash(c)) MenuItem(menu, L.Text("应用此贮藏…"), () => MutateAsync(repo, c, L.Text("应用此贮藏"), _ => repo.ApplyStashAsync(c.Hash)));
        // A mainline choice is required when picking or reverting merge commits.
        if (c.Parents.Count < 2)
        {
            MenuItem(menu, L.Text("拣选到当前分支…"), () => MutateAsync(repo, c, L.Text("拣选到当前分支"), _ => repo.CherryPickAsync(c.Hash), previewRevert: false));
            MenuItem(menu, L.Text("还原此提交…"), () => MutateAsync(repo, c, L.Text("还原此提交"), _ => repo.RevertAsync(c.Hash), previewRevert: true));
        }
        return menu;
    }

    private void MenuItem(MenuFlyout menu, string text, Func<Task> handler)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += async (_, _) => await GuardAsync(handler);
        menu.Items.Add(item);
    }

    private async Task MutateAsync(GitRepository repo, GitCommit c, string title, Func<string, Task> action, string? prompt = null, bool? previewRevert = null)
    {
        var content = new StackPanel { Spacing = 10 };
        var subject = Text($"{c.ShortHash}  {c.Subject}");
        subject.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(subject);
        if (previewRevert is bool revert)
        {
            string notice;
            try
            {
                notice = await repo.HasCommitConflictsAsync(c.Hash, revert) ? L.Text("与当前 HEAD 的合并预检发现冲突。") : L.Text("与当前 HEAD 的合并预检通过。");
            }
            catch (GitException) { notice = L.Text("当前 Git 未能完成预检。执行后将显示实际结果。"); }
            if (_repository != repo) return;
            var preview = Text(notice, 13); preview.TextWrapping = TextWrapping.Wrap;
            content.Children.Add(preview);
        }
        var input = new TextBox { Header = prompt };
        if (prompt != null) content.Children.Add(input);
        var dialog = new ContentDialog { Title = title, Content = content, PrimaryButtonText = title, CloseButtonText = L.Text("取消"),
            DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot, IsPrimaryButtonEnabled = prompt == null };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _repository != repo) return;
        try { await action(input.Text.Trim()); }
        catch (Exception ex)
        {
            await new ContentDialog { Title = title, Content = ex.Message, CloseButtonText = L.Text("关闭"), XamlRoot = XamlRoot }.ShowAsync();
        }
        // A failed pick or revert can leave a real conflict that the workspace must surface.
        if (_repository == repo) RepositoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void Copy(string value)
    {
        var data = new DataPackage();
        data.SetText(value);
        Clipboard.SetContent(data);
    }

    private async Task RunCustomAsync(GitRepository repo, string hash, string? path = null)
    {
        try { await CustomActionsDialog.RunAsync(XamlRoot, repo, path, hash); }
        finally { if (_repository == repo) RepositoryChanged?.Invoke(this, EventArgs.Empty); }
    }
}
