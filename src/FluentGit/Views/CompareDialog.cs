using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed class CompareDialog
{
    private readonly ContentDialog _dialog;
    private readonly GitRepository _repository;
    private readonly AutoSuggestBox _left, _right;
    private readonly ListView _paths = List(FileTemplate());
    private readonly ListView _diff = List(DiffTemplate(false), selectable: false);
    private readonly Grid _preview = new();
    private readonly TextBlock _status = Text("", 12, foreground: Muted);
    private readonly TextBlock _path = Text(L.Text("文件差异"), 13, true);
    private readonly TextBlock _empty = Text("", 13, foreground: Muted);
    private readonly Button _split = Icon("\uE8A9", L.Text("切换统一或并排差异"));
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _compareRead, _fileRead;
    private GitComparison? _comparison;
    private IReadOnlyList<string> _refs = [];
    private Grid? _images;
    private string? _patch;
    private bool _sideBySide;

    internal CompareDialog(XamlRoot root, GitRepository repository, string leftRevision = "HEAD", string rightRevision = "HEAD")
    {
        _repository = repository;
        _left = RevisionBox(L.Text("左侧版本"), leftRevision);
        _right = RevisionBox(L.Text("右侧版本"), rightRevision);
        var panel = new Grid { RowSpacing = 10, Width = Math.Clamp(root.Size.Width - 104, 240, 900) };
        Rows(panel, Auto, Auto, Star());
        panel.Height = Math.Clamp(root.Size.Height - 215, 180, 600);
        var controls = Grid(Star(), Auto, Star(), Auto);
        controls.ColumnSpacing = 8;
        Put(controls, _left);
        var swap = Icon("\uE8AB", L.Text("交换左右版本"));
        swap.VerticalAlignment = VerticalAlignment.Bottom;
        swap.Click += async (_, _) =>
        {
            (_left.Text, _right.Text) = (_right.Text, _left.Text);
            await CompareAsync();
        };
        Put(controls, swap, col: 1);
        Put(controls, _right, col: 2);
        var run = new Button { Content = L.Text("比较"), VerticalAlignment = VerticalAlignment.Bottom,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        run.Click += async (_, _) => await CompareAsync();
        Put(controls, run, col: 3);
        Put(panel, controls);
        _status.TextWrapping = TextWrapping.Wrap;
        Put(panel, _status, row: 1);
        var body = Grid(Star(.30), Star(.70));
        var left = new Grid();
        Rows(left, new GridLength(36), Star());
        var fileListTitle = Text(L.Text("更改文件"), 12, true, Muted);
        fileListTitle.Margin = new Thickness(10, 0, 0, 0);
        Put(left, fileListTitle);
        Put(left, _paths, row: 1);
        Put(body, new Border { Child = left, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Stroke });
        var right = new Grid();
        Rows(right, new GridLength(36), Star());
        var heading = Grid(Star(), Auto);
        heading.Padding = new Thickness(10, 0, 4, 0);
        heading.Background = HistoryVisuals.Canvas;
        Put(heading, _path);
        _split.Click += (_, _) => { _sideBySide = !_sideBySide; BindPatch(); };
        Put(heading, _split, col: 1);
        Put(right, heading);
        Put(_preview, _diff);
        EnableInlineHighlights(_diff);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Margin = new Thickness(10);
        _empty.TextWrapping = TextWrapping.Wrap;
        Put(_preview, _empty);
        Put(right, _preview, row: 1);
        Put(body, right, col: 1);
        Put(panel, Card(body), row: 2);
        _paths.SelectionChanged += async (_, _) => await SelectFileAsync();
        _dialog = new ContentDialog { Title = L.Text("比较版本"), XamlRoot = root, Content = panel, CloseButtonText = L.Text("关闭") };
        _dialog.Resources["ContentDialogMaxWidth"] = panel.Width + 64;
        _dialog.Opened += async (_, _) => await Task.WhenAll(LoadRefsAsync(), CompareAsync());
    }

    internal async Task ShowAsync()
    {
        try { await _dialog.ShowAsync(); }
        finally
        {
            _lifetime.Cancel();
            _fileRead?.Dispose();
            _compareRead?.Dispose();
            _lifetime.Dispose();
        }
    }

    private AutoSuggestBox RevisionBox(string header, string value)
    {
        var box = new AutoSuggestBox { Header = header, Text = value, PlaceholderText = L.Text("分支、标签或提交"), MinWidth = 0 };
        box.TextChanged += (sender, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                sender.ItemsSource = _refs.Where(s => s.Contains(sender.Text, StringComparison.OrdinalIgnoreCase)).Take(32).ToArray();
        };
        box.SuggestionChosen += (sender, args) => sender.Text = args.SelectedItem.ToString();
        box.QuerySubmitted += async (_, _) => await CompareAsync();
        return box;
    }

    private async Task LoadRefsAsync()
    {
        var token = _lifetime.Token;
        try
        {
            _refs = new[] { "HEAD" }.Concat(await _repository.ComparisonRefsAsync(token)).ToArray();
            token.ThrowIfCancellationRequested();
            _left.ItemsSource = _right.ItemsSource = _refs.Take(32).ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (GitException) { /* Typed revisions remain available when listing suggestions fails. */ }
    }

    private async Task CompareAsync()
    {
        _compareRead?.Cancel();
        _compareRead?.Dispose();
        _compareRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _compareRead.Token;
        _fileRead?.Cancel();
        _comparison = null;
        _paths.ItemsSource = null;
        ResetPreview(L.Text("正在比较…"));
        var left = _left.Text.Trim();
        var right = _right.Text.Trim();
        _status.Text = left + "  →  " + right;
        try
        {
            var comparison = await _repository.CompareAsync(left, right, token);
            token.ThrowIfCancellationRequested();
            _comparison = comparison;
            var rows = comparison.Files.Select(f => new HistoryFileRow(f.Path, f.Status, f.OriginalPath)).ToArray();
            _status.Text = L.Format($"{left} ({comparison.LeftHash[..9]})  →  {right} ({comparison.RightHash[..9]})   ·   {rows.Length} 个更改文件");
            _paths.ItemsSource = rows;
            if (rows.Length > 0) _paths.SelectedIndex = 0;
            else ResetPreview(L.Text("两个版本的文件内容相同"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ResetPreview(ex.Message); }
    }

    private async Task SelectFileAsync()
    {
        _fileRead?.Cancel();
        _fileRead?.Dispose();
        _fileRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _fileRead.Token;
        ResetPreview(L.Text("正在读取文件…"));
        if (_comparison is not { } cmp || _paths.SelectedItem is not HistoryFileRow row) return;
        var file = new CommitFile(row.Path, row.Status, row.OriginalPath);
        _path.Text = file.OriginalPath == null ? file.Path : $"{file.OriginalPath}  →  {file.Path}";
        ToolTipService.SetToolTip(_path, _path.Text);
        try
        {
            if (ImageComparisonView.Supports(file.Path) || ImageComparisonView.Supports(file.OriginalPath))
            {
                var before = _repository.ImageBytesAsync(cmp.LeftHash, file.OriginalPath ?? file.Path, token);
                var after = _repository.ImageBytesAsync(cmp.RightHash, file.Path, token);
                await Task.WhenAll(before, after);
                token.ThrowIfCancellationRequested();
                var versions = new GitImageComparison(new(before.Result, row.Mark == "A"), new(after.Result, row.Mark == "D"));
                var images = await ImageComparisonView.CreateAsync(versions, cmp.LeftHash[..9], cmp.RightHash[..9], token);
                token.ThrowIfCancellationRequested();
                _images = images;
                Put(_preview, images);
                _empty.Visibility = Visibility.Collapsed;
            }
            else
            {
                var patch = await _repository.ComparisonDiffAsync(cmp, file, token);
                token.ThrowIfCancellationRequested();
                _patch = patch;
                _split.IsEnabled = true;
                BindPatch();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ResetPreview(ex.Message); }
    }

    private void ResetPreview(string message)
    {
        _patch = null;
        _split.IsEnabled = false;
        if (_images != null) { _preview.Children.Remove(_images); _images = null; }
        _path.Text = L.Text("文件差异");
        ToolTipService.SetToolTip(_path, null);
        _diff.ItemsSource = null;
        _empty.Text = message;
        _empty.Visibility = Visibility.Visible;
    }

    private void BindPatch()
    {
        if (_patch == null) return;
        var rows = HistoryDiff.Parse(_patch, _sideBySide);
        _diff.ItemTemplate = DiffTemplate(_sideBySide);
        _diff.ItemsSource = rows;
        _empty.Text = L.Text("无文本差异");
        _empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
