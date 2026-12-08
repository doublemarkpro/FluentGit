using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private static bool IsStash(GitCommit c) => c.Refs.Split(", ").Any(r => r.StartsWith("stash@{", StringComparison.Ordinal) || r == "refs/stash");
    public void ShowHistoryOptions(FrameworkElement anchor) => NavigationMenu().ShowAt(anchor);

    private MenuFlyout NavigationMenu()
    {
        var menu = new MenuFlyout();
        MenuItem(menu, L.Text("跳转到引用或提交…  Ctrl+G"), JumpDialogAsync);
        MenuItem(menu, L.Text("定位当前 HEAD"), () => JumpToAsync("HEAD"));
        MenuItem(menu, _detailsCard.Visibility == Visibility.Visible ? L.Text("收起提交详情") : L.Text("展开提交详情"),
            () => { ToggleInspector(); return Task.CompletedTask; });
        menu.Items.Add(new MenuFlyoutSeparator());
        MenuItem(menu, L.Text("筛选单个引用…"), ManageReferenceVisibilityAsync);
        void Option(string label, bool value, Action<bool> set)
        {
            var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = value };
            item.Click += async (_, _) => await GuardAsync(async () =>
            {
                set(item.IsChecked);
                await SaveGraphDisplayAsync();
                await QueryAsync(reset: true);
            });
            menu.Items.Add(item);
        }
        Option(L.Text("显示标签"), _includeTags, v => _includeTags = v);
        Option(L.Text("显示贮藏"), _includeStashes, v => _includeStashes = v);
        Option(L.Text("包含引用日志（reflog）"), _includeReflog, v => _includeReflog = v);
        Option(L.Text("仅沿第一父提交"), _firstParent, v => _firstParent = v);
        Option(L.Text("搜索改动行内容"), _searchDiff, v =>
        {
            _searchDiff = v;
            _search.PlaceholderText = v ? L.Text("搜索增加或删除的文本") : L.Text("搜索说明、作者、路径或哈希");
        });
        Option(L.Text("仅查看当前分支"), _activeBranchOnly, v => { _activeBranchOnly = v; _jumpLabel = _fileRevision = _fileScope = null; _directoryScope = false; });
        menu.Items.Add(new MenuFlyoutSeparator());
        MenuItem(menu, L.Text("收起所有合并"), () => SetAllFolded(true));
        MenuItem(menu, L.Text("展开所有合并"), () => SetAllFolded(false));
        if (_repository is { IsBare: false } repository)
            MenuItem(menu, repository.IsBisecting ? L.Text("继续二分查找…") : L.Text("开始二分查找…"), BisectDialogAsync);
        return menu;
    }

    private bool Folded(GitCommit commit) => commit.Parents.Count > 1 && (_foldDefault ^ _foldOverrides.Contains(commit.Hash));
    private Task SetAllFolded(bool fold)
    {
        _foldDefault = fold;
        _foldOverrides.Clear();
        ShowRows(Selected?.Hash);
        return SaveGraphDisplayAsync();
    }

    private Task SetFolded(bool fold)
    {
        if (Selected is not { } commit || commit.Parents.Count <= 1 || _firstParent || _fileScope != null || _search.Text.Trim().Length > 0) return Task.CompletedTask;
        if (fold == _foldDefault) _foldOverrides.Remove(commit.Hash); else _foldOverrides.Add(commit.Hash);
        ShowRows(commit.Hash);
        _history.ScrollIntoView(_history.SelectedItem);
        return SaveGraphDisplayAsync();
    }

    public void ToggleInspector()
    {
        ShowInspector(_detailsCard.Visibility != Visibility.Visible);
        _ = GuardAsync(SaveGraphDisplayAsync);
    }

    private void ShowInspector(bool show)
    {
        _detailsCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _detailsRow.Height = show ? Star(_detailWeight) : new GridLength(0);
        _divider.Visibility = _detailsCard.Visibility;
    }

    public async Task LoadPathAsync(GitRepository repository, string revision, string path, bool directory, CancellationToken cancellationToken = default)
    {
        var unchanged = _repository?.Root == repository.Root && _fileRevision == revision && _fileScope == path && _directoryScope == directory;
        _repository = repository;
        _outerToken = cancellationToken;
        _revision = _fileRevision = revision;
        _fileScope = path.TrimEnd('/');
        _directoryScope = directory;
        _jumpLabel = null;
        await LoadGraphDisplayAsync(repository, cancellationToken);
        if (_repository != repository) return;
        if (!unchanged) ClearSearch();
        await QueryAsync(reset: true, keepExtent: unchanged);
    }

    public async Task JumpToAsync(string revision)
    {
        if (_repository is not { } repo) return;
        var hash = await repo.ResolveCommitAsync(revision, _outerToken);
        if (_repository != repo) return;
        var row = _history.Items.OfType<HistoryGraphRow>().FirstOrDefault(r => r.Commit.Hash == hash);
        if (row == null)
        {
            _fileScope = null;
            _directoryScope = false;
            _jumpLabel = revision;
            _fileRevision = hash;
            ClearSearch();
            await QueryAsync(reset: true);
            row = _history.Items.OfType<HistoryGraphRow>().FirstOrDefault(r => r.Commit.Hash == hash);
        }
        if (row == null) return;
        _history.SelectedItem = row;
        _history.ScrollIntoView(row, ScrollIntoViewAlignment.Leading);
        _history.Focus(FocusState.Programmatic);
    }

    private void ClearSearch()
    {
        _ignoreSearch = true;
        try { _search.Text = ""; } finally { _ignoreSearch = false; }
    }

    private async Task JumpDialogAsync()
    {
        if (_repository is not { } repo) return;
        var names = new[] { "HEAD" }.Concat(await repo.ComparisonRefsAsync()).ToArray();
        var box = new AutoSuggestBox { Header = L.Text("分支、标签、贮藏或提交哈希"), Text = "HEAD" };
        box.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                box.ItemsSource = names.Where(n => n.Contains(box.Text, StringComparison.OrdinalIgnoreCase)).Take(48).ToArray();
        };
        box.SuggestionChosen += (_, e) => box.Text = e.SelectedItem.ToString();
        var dialog = new ContentDialog { Title = L.Text("跳转到提交"), XamlRoot = XamlRoot, Content = box, PrimaryButtonText = L.Text("跳转"),
            CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && repo == _repository) await JumpToAsync(box.Text.Trim());
    }

    private void Shortcut(UIElement element, VirtualKey key, VirtualKeyModifiers modifiers, Func<Task> callback)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers, ScopeOwner = element };
        shortcut.Invoked += async (_, args) => { args.Handled = true; await GuardAsync(callback); };
        element.KeyboardAccelerators.Add(shortcut);
    }

    private async Task GuardAsync(Func<Task> callback)
    {
        try { await callback(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (XamlRoot != null) await new ContentDialog { Title = L.Text("Git 操作失败"), Content = ex.Message, XamlRoot = XamlRoot, CloseButtonText = L.Text("关闭") }.ShowAsync();
        }
    }

    private async Task ResetDialogAsync(GitRepository repo, GitCommit c)
    {
        var options = new ComboBox { Header = L.Text("重置模式"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { L.Text("Soft · 保留暂存区与工作区"), L.Text("Mixed · 重置暂存区"), L.Text("Hard · 重置暂存区与工作区") }, SelectedIndex = 0 };
        string[] effects = [L.Text("仅移动 HEAD。已暂存与未暂存的内容均保留。"), L.Text("将暂存区重置到选定版本。工作区中的文件内容保留。"), L.Text("工作区与暂存区将被选定提交覆盖。未提交的跟踪文件改动以及阻挡检出的未跟踪文件可能丢失。")];
        var hint = new TextBlock { Text = effects[0], TextWrapping = TextWrapping.Wrap };
        options.SelectionChanged += (_, _) => { if (options.SelectedIndex >= 0) hint.Text = effects[options.SelectedIndex]; };
        var pane = new StackPanel { Spacing = 12 };
        pane.Children.Add(Text($"{c.ShortHash}  {c.Subject}", 14, true));
        pane.Children.Add(options); pane.Children.Add(hint);
        var dialog = new ContentDialog { Content = pane, Title = L.Text("重置当前 HEAD 到此提交"), XamlRoot = XamlRoot,
            PrimaryButtonText = L.Text("执行重置"), CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || repo != _repository) return;
        await repo.ResetToAsync(c.Hash, (HistoryResetMode)options.SelectedIndex);
        RepositoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task BisectDialogAsync()
    {
        if (_repository is not { } repo) return;
        var state = await repo.BisectStateAsync();
        var pane = new StackPanel { Spacing = 9 };
        var dialog = new ContentDialog { Title = L.Text("二分查找"), Content = pane, XamlRoot = XamlRoot, CloseButtonText = L.Text("取消"),
            DefaultButton = ContentDialogButton.Close };
        if (state == null)
        {
            var good = new TextBox { Header = L.Text("已知正常版本"), Text = Selected?.ShortHash ?? "" };
            var bad = new TextBox { Header = L.Text("已知异常版本"), Text = "HEAD" };
            pane.Children.Add(good); pane.Children.Add(bad);
            pane.Children.Add(new TextBlock { Text = L.Text("Git 将检出中间提交。测试后回到此处标记结果。"), TextWrapping = TextWrapping.Wrap });
            dialog.PrimaryButtonText = L.Text("开始测试");
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || repo != _repository) return;
            await repo.StartBisectAsync(good.Text.Trim(), bad.Text.Trim());
        }
        else
        {
            pane.Children.Add(Text(L.Format($"当前测试版本  {state.CurrentHash[..9]}"), 14, true));
            var log = new TextBlock { Text = state.Log, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = Mono, FontSize = 12 };
            pane.Children.Add(new ScrollViewer { Content = log, MaxHeight = Math.Clamp(ActualHeight * .30, 90, 240) });
            var mark = new ComboBox { Header = L.Text("此版本的测试结果"), ItemsSource = new[] { L.Text("正常（good）"), L.Text("异常（bad）"), L.Text("跳过（skip）") }, SelectedIndex = 0 };
            pane.Children.Add(mark);
            dialog.PrimaryButtonText = L.Text("记录结果"); dialog.SecondaryButtonText = L.Text("结束并返回");
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None || repo != _repository) return;
            if (choice == ContentDialogResult.Secondary) await repo.EndBisectAsync();
            else
            {
                var output = await repo.MarkBisectAsync((BisectMark)mark.SelectedIndex, state.CurrentHash);
                await new ContentDialog { Title = L.Text("二分查找结果"), Content = new ScrollViewer { MaxHeight = 320, Content =
                    new TextBlock { Text = output, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap } },
                    XamlRoot = XamlRoot, CloseButtonText = L.Text("关闭") }.ShowAsync();
            }
        }
        if (_repository != repo) return;
        await JumpToAsync("HEAD");
        RepositoryChanged?.Invoke(this, EventArgs.Empty);
    }
}
