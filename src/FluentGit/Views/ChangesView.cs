using FluentGit.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace FluentGit.Views;

public sealed partial class ChangesView : UserControl
{
    private double? fileFraction;
    private PaneDivider _filesDivider = null!;
    internal void BindLayout(WorkspaceLayout layout, Action save)
    {
        fileFraction = layout.ChangesFiles;
        _filesDivider.ResizeCompleted += () => { layout.ChangesFiles = fileFraction; save(); };
    }

    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _draftDirty;
    private AppWindow? _draftWindow;
    private GitRepository? _repository;
    private RepositorySnapshot? _snapshot;
    private ChangesFileRow? _selectedFile;
    private ChangesDiff? _diff;
    private CancellationTokenSource? _refreshRequest;
    private CancellationTokenSource? _diffRequest;
    private string? _largePatch;
    private bool _utf8Patch;
    private string _beforeAmend = "";
    private string? _amendSeed;
    private bool _applyingState;
    private bool _writing;
    private bool _ready;
    private bool _canDiscard;
    private bool _discardPending;
    private bool _canOpenFile;
    public event EventHandler? RepositoryChanged;
    public bool IsWorking => _writing;

    public ChangesView()
    {
        InitializeComponent();
        UiText.BindHeaderHeight(HeadingRow);
        HeadingRow.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 510 * RecoveryCaption.FontSize / 14;
            RecoveryCaption.Visibility = Visible(!compact);
            RecoveryIcon.Visibility = Visible(compact);
        };
        MessageHeading.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < (RecentCaption.Text.Length > 6 ? 222 : 146) * RecentCaption.FontSize / 12;
            RecentCaption.Visibility = Visible(!compact);
            RecentIcon.Visibility = Visible(compact);
        };
        _ready = true;
        Preview.SelectionMode = ListViewSelectionMode.Extended;
        UnstagedList.SelectionMode = StagedList.SelectionMode = ListViewSelectionMode.Extended;
        _draftTimer.Tick += (_, _) => SaveDraft();
        Loaded += (_, _) =>
        {
            _draftWindow = AppWindow.GetFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
            _draftWindow.Closing += FlushClosingDraft;
        };
        Unloaded += (_, _) =>
        {
            SaveDraft();
            if (_draftWindow != null) _draftWindow.Closing -= FlushClosingDraft;
            _draftWindow = null;
        };
        SubjectBox.TextChanging += (_, _) => DraftChanged();
        BodyBox.TextChanging += (_, _) => DraftChanged();
        PreviewKeyDown += ChangesKeyDown;
        void ResizeFiles(double width)
        {
            double max = Math.Max(110, Workspace.ActualWidth - 190);
            FilesColumn.Width = new GridLength(Math.Clamp(width, Math.Min(170, max), max));
        }
        Workspace.Children.Add(_filesDivider = new PaneDivider(Workspace, true, L.Text("调整文件列表与差异宽度"), () => FilesColumn.ActualWidth, width =>
        {
            if (Workspace.ActualWidth <= 0) return;
            double fraction = width / Workspace.ActualWidth;
            foreach (var snap in new[] { 1d / 3, .5, 2d / 3 })
                if (Math.Abs(fraction - snap) * Workspace.ActualWidth < 5) { fraction = snap; break; }
            ResizeFiles(fraction * Workspace.ActualWidth);
            fileFraction = FilesColumn.Width.Value / Workspace.ActualWidth;
        }));
        Workspace.SizeChanged += (_, e) => ResizeFiles(fileFraction is double ratio ? e.NewSize.Width * ratio : Math.Clamp(e.NewSize.Width * .34, 228, 315));
        UpdateActions();
    }

    public async Task SetRepositoryAsync(GitRepository repository, RepositorySnapshot? fresh = null)
    {
        if (_repository?.Root != repository.Root)
        {
            SaveDraft();
            _refreshRequest?.Cancel();
            _diffRequest?.Cancel();
            _snapshot = null;
            _selectedFile = null;
            _applyingState = true;
            ChangesDraft? draft = null;
            try { draft = ChangesDraft.Read(repository.Root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(ex); }
            CommitMessage = draft?.Text ?? "";
            AmendBox.IsChecked = draft?.Amend == true;
            _beforeAmend = draft?.BeforeAmend ?? "";
            _amendSeed = draft?.AmendSeed;
            StagedList.ItemsSource = null;
            UnstagedList.ItemsSource = null;
            ErrorNotice.IsOpen = false;
            _applyingState = false;
            ClearPreview();
            Summary.Text = "";
            OperationPanel.Visibility = Visibility.Collapsed;
            UpdateNotices();
        }
        _repository = repository;
        await ReloadAsync(fresh);
    }

    public Task RefreshAsync(RepositorySnapshot? fresh = null) => _writing ? Task.CompletedTask : ReloadAsync(fresh);

    private void DraftChanged()
    {
        if (!_ready || _applyingState || _repository is null) return;
        _draftDirty = true;
        _draftTimer.Stop();
        _draftTimer.Start();
    }

    private void FlushClosingDraft(AppWindow sender, AppWindowClosingEventArgs e) => SaveDraft();

    private void SaveDraft()
    {
        _draftTimer.Stop();
        if (!_draftDirty || _repository is null) return;
        try
        {
            new ChangesDraft(CommitMessage, AmendBox.IsChecked == true, _beforeAmend, _amendSeed).Save(_repository.Root);
            _draftDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(ex); }
    }

    private async Task ReloadAsync(RepositorySnapshot? fresh = null)
    {
        if (_repository is not { } repo)
            return;
        _refreshRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _refreshRequest = request;
        try
        {
            var snapshot = fresh ?? await repo.SnapshotAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            bool keepLists = _snapshot != null && _snapshot.Changes.SequenceEqual(snapshot.Changes);
            _snapshot = snapshot;
            RecoveryButton.Visibility = Visible(repo.HasDiscardCopies());
            var oldSelection = _selectedFile;
            var selectedPaths = SelectedFiles().Select(f => f.File.Path).ToHashSet(StringComparer.Ordinal);
            var unstaged = keepLists && UnstagedList.ItemsSource is List<ChangesFileRow> oldUnstaged
                ? oldUnstaged : snapshot.Changes.Where(x => x.Unstaged).Select(x => new ChangesFileRow(x, false)).ToList();
            var staged = keepLists && StagedList.ItemsSource is List<ChangesFileRow> oldStaged
                ? oldStaged : snapshot.Changes.Where(x => x.Staged).Select(x => new ChangesFileRow(x, true)).ToList();
            _applyingState = true;
            UnstagedList.ItemsSource = unstaged;
            StagedList.ItemsSource = staged;
            var preferredList = oldSelection?.Staged == true ? staged : unstaged;
            var otherList = oldSelection?.Staged == true ? unstaged : staged;
            var next = preferredList.Concat(otherList).FirstOrDefault(r => r.File.Path == oldSelection?.File.Path)
                ?? preferredList.FirstOrDefault() ?? otherList.FirstOrDefault();
            if (next is not null)
            {
                var list = next.Staged ? StagedList : UnstagedList;
                list.SelectedItem = next;
                foreach (var row in (next.Staged ? staged : unstaged).Where(r => r != next && selectedPaths.Contains(r.File.Path)))
                    if (!list.SelectedItems.Contains(row)) list.SelectedItems.Add(row);
            }
            if (!snapshot.HasHead || (snapshot.Operation is not null && !snapshot.RebaseEdit))
                AmendBox.IsChecked = false;
            _applyingState = false;

            UnstagedCount.Text = unstaged.Count.ToString();
            StagedCount.Text = staged.Count.ToString();
            NoStaged.Visibility = Visible(staged.Count == 0);
            NoUnstaged.Visibility = Visible(unstaged.Count == 0);
            Summary.Text = snapshot.Changes.Count == 0 ? L.Text("工作区干净") : L.Format($"{snapshot.Changes.Count} 个文件");
            StageAll.IsEnabled = unstaged.Any(x => !x.File.Conflict);
            UnstageAll.IsEnabled = staged.Count > 0;
            OperationPanel.Visibility = Visible(snapshot.Operation is not null);
            var operation = OperationName(snapshot.Operation);
            var conflicts = snapshot.Changes.Count(x => x.Conflict);
            OperationLabel.Text = snapshot.RebaseEdit ? L.Text("变基已暂停，可修订当前提交后继续") :
                conflicts == 0 ? L.Format($"{operation}进行中") : L.Format($"{operation}进行中 · {conflicts} 个冲突");
            UpdateNotices();
            await SelectAsync(next);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) ShowError(ex); }
        finally
        {
            if (_refreshRequest == request) _refreshRequest = null;
            _applyingState = false;
            UpdateActions();
        }
    }

    private async void FileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _applyingState) return;
        var list = (ListView)sender;
        var file = e.AddedItems.OfType<ChangesFileRow>().LastOrDefault() ?? list.SelectedItems.OfType<ChangesFileRow>().LastOrDefault();
        _applyingState = true;
        if (file is not null) (file.Staged ? UnstagedList : StagedList).SelectedItems.Clear();
        _applyingState = false;
        await SelectAsync(file);
    }

    private ChangesFileRow[] SelectedFiles() =>
        (_selectedFile?.Staged == true ? StagedList : UnstagedList).SelectedItems.OfType<ChangesFileRow>().ToArray();

    private string? displayedPatch;
    private async Task SelectAsync(ChangesFileRow? file)
    {
        _diffRequest?.Cancel();
        bool retain = file != null && file == _selectedFile && displayedPatch != null && !IsImage(file);
        _selectedFile = file;
        _canDiscard = file is { Staged: false, File.Conflict: false } && _repository is { } current &&
            !Directory.Exists(Path.Combine(current.Root, file.File.Path));
        _canOpenFile = file is not null && _repository is { } workspace && File.Exists(Path.Combine(workspace.Root, file.File.Path));
        if (!retain) ClearPreview();
        if (file is null || _repository is not { } repo)
            return;

        using var request = new CancellationTokenSource();
        _diffRequest = request;
        UpdateActions();
        void PrepareHeader()
        {
            FileTitle.Text = file.Name;
            FileSubtitle.Text = (file.Staged ? L.Text("已暂存 · ") : L.Text("未暂存 · ")) + file.File.Path;
            FileSubtitle.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(FileTitle, file.Description);
            ToolTipService.SetToolTip(FileSubtitle, null);
            EmptyText.Text = L.Text("正在读取差异…");
        }
        // A no-op refresh also preserves the legacy encoding warning or empty-diff message.
        if (!retain) PrepareHeader();
        try
        {
            if (IsImage(file))
            {
                await ShowImageComparisonAsync(repo, file, request.Token);
                return;
            }
            var (patch, utf8) = await repo.WorkingPreviewAsync(file.File.Path, file.Staged, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (retain && displayedPatch == patch && utf8 == _utf8Patch) return;
            if (retain)
            {
                PrepareHeader();
                _diff = null;
                Preview.ItemsSource = null;
                UpdateMatches();
                PreviewEmpty.Visibility = Visibility.Visible;
            }
            _utf8Patch = utf8;
            if (!utf8)
            {
                FileSubtitle.Text = L.Text("旧编码预览 · 请按整个文件暂存或撤回") + "  ·  " + file.File.Path;
                ToolTipService.SetToolTip(FileSubtitle, FileSubtitle.Text);
            }
            if (patch.Length > 600_000)
            {
                displayedPatch = null;
                _largePatch = patch;
                EmptyText.Text = L.Format($"此差异包含 {patch.Count(c => c == '\n'):N0} 行");
                LoadLarge.Visibility = Visibility.Visible;
                return;
            }
            DisplayPatch(patch);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
            {
                ClearPreview();
                EmptyText.Text = L.Text("无法读取文件差异");
                ShowError(ex);
            }
        }
        finally
        {
            if (_diffRequest == request) _diffRequest = null;
            UpdateActions();
        }
    }

    private void ClearPreview()
    {
        displayedPatch = null;
        _diff = null;
        _largePatch = null;
        ImagePreview.Content = null;
        ImagePreview.Visibility = Visibility.Collapsed;
        Preview.ItemsSource = null;
        UpdateMatches();
        LoadLarge.Visibility = Visibility.Collapsed;
        EmptyText.Text = _snapshot?.Changes.Count == 0 ? L.Text("所有更改均已提交") : L.Text("选择文件以查看差异");
        EmptyIcon.Glyph = _snapshot?.Changes.Count == 0 ? "\uE73E" : "\uE8A5";
        PreviewEmpty.Visibility = Visibility.Visible;
        FileTitle.Text = L.Text("文件差异");
        ToolTipService.SetToolTip(FileTitle, null);
        FileSubtitle.Visibility = Visibility.Collapsed;
        UpdateActions();
    }

    private void DisplayPatch(string patch)
    {
        displayedPatch = patch.Length <= 600_000 ? patch : null;
        _largePatch = null;
        LoadLarge.Visibility = Visibility.Collapsed;
        _diff = ChangesDiff.Parse(patch, _utf8Patch);
        if (_diff.Lines.Count == 0)
        {
            EmptyText.Text = L.Text("没有可显示的文本差异");
            PreviewEmpty.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewEmpty.Visibility = Visibility.Collapsed;
            RenderRows();
        }
    }

    private void RenderRows()
    {
        var split = LayoutMode.SelectedIndex == 1;
        Preview.ItemTemplate = (DataTemplate)Resources[split ? "SplitRow" : "UnifiedRow"];
        Preview.ItemsSource = _diff is null ? null : ChangesPreviewRow.Build(_diff, split);
        UpdateActions();
        UpdateMatches();
    }

    private void LayoutModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) RenderRows();
    }

    private void LoadLargeClicked(object sender, RoutedEventArgs e)
    {
        if (_largePatch is { } patch) DisplayPatch(patch);
    }

    private static Visibility Visible(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    private (int Hunk, HashSet<int> Offsets) SelectedLines()
    {
        var hunk = -1;
        var offsets = new HashSet<int>();
        foreach (var row in Preview.SelectedItems.OfType<ChangesPreviewRow>())
        {
            if (hunk != -1 && row.Hunk != hunk) return (-1, []);
            hunk = row.Hunk;
            offsets.UnionWith(row.ChangedOffsets());
        }
        return (hunk, offsets);
    }

    private void UpdateActions()
    {
        if (!_ready) return;
        IsEnabled = !_writing;
        var operation = _snapshot?.Operation;
        AmendBox.IsEnabled = _snapshot?.HasHead == true && (operation is null || _snapshot.RebaseEdit);
        RecentMessages.IsEnabled = _snapshot != null;
        var canCommit = AmendBox.IsChecked == true || _snapshot?.Changes.Any(x => x.Staged) == true;
        CommitButton.Content = AmendBox.IsChecked == true ? L.Text("修订提交") : L.Text("提交");
        CommitButton.IsEnabled = canCommit && !string.IsNullOrWhiteSpace(SubjectBox.Text) &&
            _snapshot?.Changes.Any(x => x.Conflict) != true &&
            (operation is null or "merge" || (_snapshot?.RebaseEdit == true && AmendBox.IsChecked == true));
        ActionStrip.Visibility = Visible(_selectedFile is not null);
        var conflict = _selectedFile?.File.Conflict == true;
        var image = _selectedFile != null && IsImage(_selectedFile);
        LayoutMode.Visibility = Visible(!image);
        var verb = _selectedFile?.Staged == true ? L.Text("撤回") : L.Text("暂存");
        UseOurs.Visibility = UseTheirs.Visibility = Visible(conflict);
        EditConflict.Visibility = Visible(conflict && !image);
        DiscardFile.Visibility = Visible(_canDiscard && _selectedFile is not null);
        ToggleHunk.Visibility = ToggleLine.Visibility = Visible(!conflict && !image);
        var selected = SelectedFiles();
        SaveSelection.IsEnabled = CopySelection.IsEnabled = selected.Length > 0 && selected.All(s => !s.File.Conflict);
        DiffTools.Visibility = Visible(_selectedFile is not null);
        OpenWorkingEditor.IsEnabled = _canOpenFile;
        ExternalDiff.Visibility = Visible(!conflict);
        ExternalMerge.Visibility = Visible(conflict);
        ToggleFile.Content = selected.Length > 1 ? L.Format($"{verb}所选 {selected.Length} 项") : conflict ? L.Text("标记为已解决") : L.Format($"{verb}文件");
        ToggleFile.IsEnabled = selected.Length > 0 && (selected.Length == 1 || selected.All(f => !f.File.Conflict));
        DiscardFile.Visibility = Visible(_canDiscard && selected.Length == 1);
        ToggleHunk.Content = L.Format($"{verb}区块");
        ToggleLine.Content = L.Format($"{verb}所选行");
        var (hunk, offsets) = SelectedLines();
        ToggleHunk.IsEnabled = _diffRequest == null && _diff?.CanPatch(hunk) == true;
        CopyHunk.IsEnabled = ToggleHunk.IsEnabled;
        TrackWorkingHunk.IsEnabled = !conflict && !image && _diff?.Lines.Any(l => l.Hunk >= 0) == true;
        TrackWorkingLines.IsEnabled = TrackWorkingHunk.IsEnabled && Preview.SelectedItems.Count > 0;
        ToggleLine.IsEnabled = _diffRequest == null && _diff?.CanPatchLines(hunk) == true && offsets.Count > 0;
    }

    private void PreviewSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActions();
    private void MessageChanged(object sender, TextChangedEventArgs e) => UpdateActions();

    private string CommitMessage
    {
        get => BodyBox.Text.Length == 0 ? SubjectBox.Text : SubjectBox.Text + "\n\n" + BodyBox.Text.ReplaceLineEndings("\n");
        set
        {
            var lines = value.ReplaceLineEndings("\n");
            int end = lines.IndexOf('\n');
            SubjectBox.Text = end < 0 ? lines : lines[..end];
            var body = end < 0 ? "" : lines[(end + 1)..];
            BodyBox.Text = body.StartsWith('\n') ? body[1..] : body;
        }
    }

    private void AmendBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (VisualTreeHelper.GetChildrenCount(AmendBox) == 0 || VisualTreeHelper.GetChild(AmendBox, 0) is not FrameworkElement root ||
            root.FindName("NormalRectangle") is not FrameworkElement square ||
            VisualTreeHelper.GetParent(square) is not Grid glyph) return;
        // Keep the native check animation, focus and high-contrast visuals while sizing the indicator to the UI font.
        foreach (var part in new[] { square, glyph })
            foreach (var dimension in new[] { WidthProperty, HeightProperty })
                part.SetBinding(dimension, new Microsoft.UI.Xaml.Data.Binding { Source = CodeTypeface.Interface,
                    Path = new(nameof(CodeTypeface.Size)), Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay });
    }

    private async void AmendChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready || _applyingState || _repository is not { } repo) return;
        if (AmendBox.IsChecked == true)
        {
            _beforeAmend = CommitMessage;
            _amendSeed = null;
            if (CommitMessage.Length == 0)
            {
                try
                {
                    var message = await repo.HeadMessageAsync();
                    if (_repository == repo && AmendBox.IsChecked == true && CommitMessage.Length == 0)
                    {
                        CommitMessage = message;
                        _amendSeed = CommitMessage;
                    }
                }
                catch (Exception ex) { if (_repository == repo) ShowError(ex); }
            }
        }
        else
        {
            if (CommitMessage == _amendSeed) CommitMessage = _beforeAmend;
            _beforeAmend = "";
            _amendSeed = null;
        }
        DraftChanged();
        UpdateActions();
    }

    private async void StageAllClicked(object sender, RoutedEventArgs e)
    {
        var paths = _snapshot?.Changes.Where(x => x.Unstaged && !x.Conflict).Select(x => x.Path).ToArray();
        if (paths?.Length > 0) await WriteAsync(repo => repo.StageAsync(paths));
    }

    private async void UnstageAllClicked(object sender, RoutedEventArgs e)
    {
        var paths = _snapshot?.Changes.Where(x => x.Staged).Select(x => x.Path).ToArray();
        if (paths?.Length > 0) await WriteAsync(repo => repo.UnstageAsync(paths));
    }

    private async void ToggleFileClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is not { } row || _repository is not { } repo) return;
        var selected = SelectedFiles();
        if (selected.Length == 0 || (selected.Length > 1 && selected.Any(f => f.File.Conflict))) return;
        if (row.File.Conflict && !await ConfirmAsync(L.Text("标记冲突为已解决？"),
            L.Format($"将把 {row.File.Path} 当前的工作副本加入暂存区。"), L.Text("标记为已解决"))) return;
        if (_repository != repo || _selectedFile != row) return;
        var paths = selected.Select(f => f.File.Path).ToArray();
        await WriteAsync(r => row.Staged ? r.UnstageAsync(paths) : r.StageAsync(paths));
    }

    private async void ToggleHunkClicked(object sender, RoutedEventArgs e) => await ApplySelectionAsync(false);
    private async void ToggleLineClicked(object sender, RoutedEventArgs e) => await ApplySelectionAsync(true);

    private async Task ApplySelectionAsync(bool linesOnly)
    {
        if (_selectedFile is not { } row || _diff is null) return;
        var (hunk, offsets) = SelectedLines();
        if (!_diff.CanPatch(hunk) || (linesOnly && (!_diff.CanPatchLines(hunk) || offsets.Count == 0))) return;
        var patch = _diff.BuildPatch(hunk, linesOnly ? offsets : null, row.Staged);
        await WriteAsync(repo => repo.StagePatchAsync(patch, row.Staged));
    }

    private void UnstagedRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        while (source is not null && source != UnstagedList && source is not ListViewItem)
            source = VisualTreeHelper.GetParent(source);
        if (source is not ListViewItem { Content: ChangesFileRow row }) return;
        if (!UnstagedList.SelectedItems.Contains(row)) UnstagedList.SelectedItem = row;
        if (!_canDiscard || UnstagedList.SelectedItems.Count != 1) return;
        var menu = new MenuFlyout();
        var discard = new MenuFlyoutItem { Text = L.Text("丢弃此文件的更改…") };
        discard.Click += async (_, _) => await DiscardAsync(row);
        menu.Items.Add(discard);
        menu.ShowAt(UnstagedList, new FlyoutShowOptions { Position = e.GetPosition(UnstagedList) });
        e.Handled = true;
    }
    private async void DiscardFileClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is { } row) await DiscardAsync(row);
    }
    private async Task DiscardAsync(ChangesFileRow row)
    {
        if (_repository is not { } repo || row.Staged || row.File.Conflict || !_canDiscard || _discardPending || _writing) return;
        _discardPending = true;
        DiscardFile.IsEnabled = false;
        try
        {
            var review = await repo.ReviewDiscardAsync(row.File);
            if (_repository != repo || _writing || _selectedFile?.File != row.File || !_canDiscard) return;
            var untracked = row.File.IndexStatus == '?';
            var detail = untracked ? L.Text("将请求 Windows 把这个未跟踪文件移至回收站。") :
                L.Text("将把此文件的工作副本恢复为暂存区中的版本。");
            if (row.File.WorkTreeStatus != 'D')
                detail += "\n" + L.Text("原文件将在本机「丢弃记录」保留副本，直到手动清理。");
            if (await ConfirmAsync(untracked ? L.Text("移至回收站？") : L.Text("丢弃未暂存的更改？"),
                $"{row.File.Path}\n\n{detail}", untracked ? L.Text("移至回收站") : L.Text("丢弃更改")) && _repository == repo)
                await WriteAsync(r => r.DiscardAsync(review, Recycle));
        }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
        finally
        {
            _discardPending = false;
            DiscardFile.IsEnabled = true;
        }
    }

    private static void Recycle(string path) => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
        Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);

    private async void OpenRecoveryClicked(object sender, RoutedEventArgs e)
    {
        if (_repository is not { } repo || _writing || _discardPending) return;
        _discardPending = true;
        try
        {
            var review = await ShowDiscardHistoryAsync(repo);
            if (review == null || _repository != repo || _writing) return;
            var warning = review.Current == null
                ? L.Text("将在原位置重新创建文件，暂存区保持不变。")
                : L.Text("当前文件会先保存在「丢弃记录」中，之后仍能找回。暂存区保持不变。");
            if (await ConfirmAsync(L.Text("恢复到工作区？"), $"{review.Copy.Path}\n{review.Copy.Created:yyyy-MM-dd HH:mm:ss}\n\n{warning}",
                    L.Text("恢复文件")) && _repository == repo)
                await WriteAsync(r => r.RestoreDiscardAsync(review));
        }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
        finally { _discardPending = false; }
    }

    private async void RecentMessagesClicked(object sender, RoutedEventArgs e)
    {
        if (_repository is not { } repo) return;
        try
        {
            var commits = _snapshot?.HasHead == true ? await repo.HistoryAsync("HEAD", take: 12) : [];
            if (_repository != repo || RecentMessages.XamlRoot is null) return;
            var menu = new MenuFlyout();
            var templates = ClientSettings.Load().CommitTemplates;
            foreach (var (name, text) in templates.Concat(new Dictionary<string, string>
                { ["feat"] = "feat: ", ["fix"] = "fix: ", ["docs"] = "docs: " }))
            {
                var suggestion = new MenuFlyoutItem { Text = L.Text("模板") + "  ·  " + name };
                ToolTipService.SetToolTip(suggestion, text);
                suggestion.Click += (_, _) =>
                {
                    CommitMessage = string.IsNullOrWhiteSpace(CommitMessage) ? text : text + "\n\n" + CommitMessage;
                    SubjectBox.Focus(FocusState.Programmatic);
                    SubjectBox.SelectionStart = SubjectBox.Text.Length;
                };
                menu.Items.Add(suggestion);
            }
            if (commits.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var commit in commits)
            {
                var message = commit.Body.Length == 0 ? commit.Subject : $"{commit.Subject}\n\n{commit.Body}";
                var item = new MenuFlyoutItem { Text = $"{commit.ShortHash}   {commit.Subject}" };
                ToolTipService.SetToolTip(item, message);
                item.Click += (_, _) =>
                {
                    CommitMessage = message;
                    SubjectBox.Focus(FocusState.Programmatic);
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count > 0) menu.ShowAt(RecentMessages);
        }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
    }

    private async void UseOursClicked(object sender, RoutedEventArgs e) => await ResolveAsync(true);
    private async void UseTheirsClicked(object sender, RoutedEventArgs e) => await ResolveAsync(false);
    private async Task ResolveAsync(bool ours)
    {
        if (_selectedFile is not { File.Conflict: true } row || _repository is not { } repo) return;
        var side = ours ? "ours" : "theirs";
        if (await ConfirmAsync(L.Format($"采用 Git 的 {side} 版本？"), L.Format($"将替换 {row.File.Path} 的工作副本，并将结果加入暂存区。"), L.Format($"采用 {side}")) &&
            _repository == repo && _selectedFile == row)
            await WriteAsync(r => r.ResolveAsync(row.File.Path, ours));
    }

    private async void EditConflictClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is not { File.Conflict: true } row || _repository is not { } repo || XamlRoot is null) return;
        EditConflict.IsEnabled = false;
        try
        {
            var original = await repo.ReadConflictTextAsync(row.File.Path);
            if (_repository != repo || _selectedFile != row) return;
            var file = new ChangesConflict(original);
            var dialog = new ChangesConflictDialog(XamlRoot, row.File.Path, file) { RequestedTheme = ActualTheme };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && _repository == repo)
                await WriteAsync(r => r.ResolveTextAsync(row.File.Path, original, file.ResolvedBytes()));
        }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
        finally { EditConflict.IsEnabled = true; }
    }

    private async void CommitClicked(object sender, RoutedEventArgs e) => await CommitAsync();
    private async void MessageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            await CommitAsync();
        }
    }

    private async Task CommitAsync()
    {
        if (!CommitButton.IsEnabled || _writing) return;
        var amend = AmendBox.IsChecked == true;
        var message = CommitMessage;
        await WriteAsync(repo => repo.CommitAsync(message, amend), () =>
        {
            _applyingState = true;
            AmendBox.IsChecked = false;
            _beforeAmend = "";
            _amendSeed = null;
            CommitMessage = "";
            _applyingState = false;
            _draftDirty = true;
            SaveDraft();
        });
    }

    private static string OperationName(string? operation) => operation switch
    {
        "merge" => L.Text("合并"), "rebase" => L.Text("变基"), "cherry-pick" => L.Text("拣选"), "revert" => L.Text("还原提交"), _ => L.Text("Git 操作")
    };
    private async void ContinueOperation(object sender, RoutedEventArgs e) => await WriteAsync(repo => repo.ContinueAsync());
    private async void AbortOperation(object sender, RoutedEventArgs e)
    {
        if (_repository is not { } repo || _snapshot?.Operation is not { } op) return;
        var name = OperationName(op);
        if (await ConfirmAsync(L.Format($"中止{name}？"), L.Text("Git 将尝试恢复操作开始前的状态。当前的冲突解决结果可能会丢失。"), L.Format($"中止{name}")) && _repository == repo)
            await WriteAsync(r => r.AbortAsync());
    }

    private async Task<bool> ConfirmAsync(string title, string content, string accept)
    {
        if (XamlRoot is null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title, Content = content,
            PrimaryButtonText = accept, CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task WriteAsync(Func<GitRepository, Task> action, Action? onSuccess = null)
    {
        if (_repository is not { } repo || _writing) return;
        _writing = true;
        ErrorNotice.IsOpen = false;
        UpdateActions();
        var completed = false;
        try
        {
            await action(repo);
            if (_repository == repo)
            {
                onSuccess?.Invoke();
                await ReloadAsync();
                completed = true;
            }
        }
        catch (Exception ex)
        {
            if (_repository == repo)
            {
                await ReloadAsync();
                ShowError(ex);
            }
        }
        finally { _writing = false; UpdateActions(); }
        if (completed && _repository == repo) RepositoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowError(Exception ex)
    {
        ErrorNotice.Message = ex.Message;
        ErrorNotice.IsOpen = true;
        UpdateNotices();
    }
    private void NoticeClosed(InfoBar sender, InfoBarClosedEventArgs args) => UpdateNotices();
    private void UpdateNotices() => Notices.Visibility = Visible(ErrorNotice.IsOpen || OperationPanel.Visibility == Visibility.Visible);
}
