using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit.Views;

public sealed class RebaseDialog
{
    private sealed class Draft(GitCommit commit)
    {
        public GitCommit Commit { get; } = commit;
        public RebaseAction Action { get; set; }
        public string Message { get; set; } = string.IsNullOrEmpty(commit.Body) ? commit.Subject : commit.Subject + "\n\n" + commit.Body;
    }

    private static readonly string[] Actions = [L.Text("保留"), L.Text("改写说明"), L.Text("暂停编辑"), L.Text("合并并保留说明"), L.Text("合并并丢弃说明"), L.Text("丢弃提交")];
    private readonly GitRepository _repo;
    private readonly string _branch;
    private readonly string _head;
    private readonly ContentDialog _dialog;
    private readonly List<GitCommit> _available = [];
    private readonly List<Draft> _plan = [];
    private readonly ComboBox _range = new() { Header = L.Text("改写范围"), MinWidth = 175 };
    private readonly CheckBox _updateRefs = new() { Content = L.Text("同步移动指向改写提交的其他本地分支") };
    private readonly ComboBox _action = new() { ItemsSource = Actions, MinWidth = 150 };
    private readonly TextBox _message = new() { Header = L.Text("新的提交说明"), AcceptsReturn = true, MinHeight = 64, MaxHeight = 100, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notice = Label("", 12, Muted);
    private readonly ListView _rows = new() { SelectionMode = ListViewSelectionMode.Single, SingleSelectionFollowsFocus = false };
    private readonly Button _earlier;
    private readonly Button _up;
    private readonly Button _down;
    private bool _binding;

    public static async Task<bool> ShowAsync(XamlRoot root, GitRepository repo)
    {
        var snapshot = await repo.SnapshotAsync();
        if (!snapshot.HasHead) throw new InvalidOperationException(L.Text("仓库还没有提交。"));
        if (snapshot.Operation is not null) throw new InvalidOperationException(L.Text("请先完成正在进行的 Git 操作。"));
        if (snapshot.Changes.Any(f => f.IndexStatus != '?')) throw new InvalidOperationException(L.Text("请提交或储藏已跟踪文件的更改后再变基。"));
        var history = await repo.HistoryAsync("HEAD", take: 51);
        if (history.Count == 0 || history[0].Parents.Count > 1) throw new InvalidOperationException(L.Text("HEAD 是合并边界，当前没有可改写的线性提交。"));
        var editor = new RebaseDialog(root, repo, snapshot.Branch, history[0].Hash);
        editor.AddCandidates(history);
        editor._range.SelectedIndex = Math.Min(4, editor._available.Count - 1);
        if (await editor._dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        await repo.InteractiveRebaseAsync(editor._branch, editor._head, editor._plan.Select(
            s => new RebaseStep(s.Commit.Hash, s.Action, s.Message)).ToArray(), updateRefs: editor._updateRefs.IsChecked == true);
        return true;
    }

    private RebaseDialog(XamlRoot root, GitRepository repo, string branch, string head)
    {
        _repo = repo;
        _branch = branch;
        _head = head;
        var panel = new StackPanel { Spacing = 12, Width = Math.Clamp(root.Size.Width - 120, 280, 470) };
        _dialog = new ContentDialog
        {
            XamlRoot = root, Title = L.Text("交互式变基"), Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(240, root.Size.Height - 220) },
            CloseButtonText = L.Text("取消"), PrimaryButtonText = L.Text("改写历史"), IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Close
        };
        var rangeBar = Row(12);
        _earlier = Button(L.Text("加载更早提交"), "\uE70E", LoadEarlier);
        _earlier.VerticalAlignment = VerticalAlignment.Bottom;
        rangeBar.Children.Add(_range); rangeBar.Children.Add(_earlier);
        panel.Children.Add(rangeBar);
        panel.Children.Add(Label(branch + L.Text("  ·  执行顺序从上到下"), 13, Muted));
        _rows.Height = Math.Clamp(root.Size.Height * .29, 110, 245);
        _rows.Background = Brush(CanvasColor);
        _rows.BorderBrush = Brush(Line);
        _rows.BorderThickness = new(1);
        _rows.CornerRadius = new(7);
        Name(_rows, L.Text("提交执行顺序"));
        panel.Children.Add(_rows);
        var tools = Row(8);
        _up = IconButton(L.Text("上移此提交"), "\uE74A", (_, _) => Move(-1));
        _down = IconButton(L.Text("下移此提交"), "\uE74B", (_, _) => Move(1));
        _up.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Up, Modifiers = VirtualKeyModifiers.Menu });
        _down.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Down, Modifiers = VirtualKeyModifiers.Menu });
        ToolTipService.SetToolTip(_up, L.Text("上移此提交 (Alt+↑)"));
        ToolTipService.SetToolTip(_down, L.Text("下移此提交 (Alt+↓)"));
        Name(_action, L.Text("选中提交的操作"));
        tools.Children.Add(_up); tools.Children.Add(_down); tools.Children.Add(_action);
        panel.Children.Add(tools);
        panel.Children.Add(_message);
        panel.Children.Add(_updateRefs);
        _notice.TextWrapping = TextWrapping.Wrap;
        _notice.TextTrimming = TextTrimming.None;
        AutomationProperties.SetLiveSetting(_notice, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        panel.Children.Add(_notice);
        _range.SelectionChanged += (_, _) => { if (!_binding) ChangeRange(); };
        _rows.SelectionChanged += (_, _) => { if (!_binding) BindEditor(); };
        _action.SelectionChanged += (_, _) =>
        {
            if (_binding || Selected is not { } draft || _action.SelectedIndex < 0) return;
            draft.Action = (RebaseAction)_action.SelectedIndex;
            Draw(_rows.SelectedIndex);
        };
        _message.TextChanged += (_, _) =>
        {
            if (_binding || Selected is not { } draft) return;
            draft.Message = _message.Text;
            Validate();
        };
    }

    private Draft? Selected => _rows.SelectedIndex >= 0 && _rows.SelectedIndex < _plan.Count ? _plan[_rows.SelectedIndex] : null;

    private async void LoadEarlier(object sender, RoutedEventArgs args)
    {
        _earlier.IsEnabled = false;
        try
        {
            AddCandidates(await _repo.HistoryAsync(_head, skip: _available.Count, take: 51));
        }
        catch (Exception ex) { _notice.Text = ex.Message; }
        finally { _earlier.IsEnabled = true; }
    }

    private void AddCandidates(IReadOnlyList<GitCommit> page)
    {
        var linear = page.TakeWhile(c => c.Parents.Count <= 1).ToList();
        _binding = true;
        foreach (var commit in linear.Take(50))
        {
            _available.Add(commit);
            _range.Items.Add(L.Format($"最近 {_available.Count} 条 · {commit.ShortHash}"));
        }
        _binding = false;
        _earlier.Visibility = linear.Count > 50 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChangeRange()
    {
        var chosen = _available.Take(_range.SelectedIndex + 1).Reverse().ToList();
        var included = chosen.Select(c => c.Hash).ToHashSet();
        _plan.RemoveAll(s => !included.Contains(s.Commit.Hash));
        var retained = _plan.Select(s => s.Commit.Hash).ToHashSet();
        _plan.InsertRange(0, chosen.Where(c => !retained.Contains(c.Hash)).Select(c => new Draft(c)));
        Draw(0);
    }

    private void Move(int direction)
    {
        var index = _rows.SelectedIndex;
        var next = index + direction;
        if (next < 0 || next >= _plan.Count || index < 0) return;
        (_plan[index], _plan[next]) = (_plan[next], _plan[index]);
        Draw(next);
    }

    private void Draw(int selection)
    {
        _binding = true;
        _rows.Items.Clear();
        foreach (var draft in _plan)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = new(68) });
            row.ColumnDefinitions.Add(StarCol());
            row.ColumnDefinitions.Add(AutoCol());
            var hash = Label(draft.Commit.ShortHash, 12, Muted);
            Place(row, hash);
            Place(row, Label(draft.Commit.Subject, 13, Ink, true), column: 1);
            var badge = Label(draft.Action.ToString().ToLowerInvariant(), 11, draft.Action == RebaseAction.Drop ? "#B24C41" : Green);
            Place(row, badge, column: 2);
            var item = new ListViewItem { Content = row, MinHeight = 34, Padding = new(8, 3, 8, 3), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Name(item, $"{draft.Commit.ShortHash} {draft.Commit.Subject} · {Actions[(int)draft.Action]}");
            ToolTipService.SetToolTip(item, draft.Commit.Subject + "\n" + draft.Commit.Author);
            _rows.Items.Add(item);
        }
        _rows.SelectedIndex = selection;
        if (_rows.SelectedItem is { } selected) _rows.ScrollIntoView(selected);
        _binding = false;
        BindEditor();
    }

    private void BindEditor()
    {
        var draft = Selected;
        if (draft is null) return;
        _binding = true;
        _action.SelectedIndex = (int)draft.Action;
        _message.Text = draft.Message;
        _message.Visibility = draft.Action == RebaseAction.Reword ? Visibility.Visible : Visibility.Collapsed;
        _up.IsEnabled = _rows.SelectedIndex > 0;
        _down.IsEnabled = _rows.SelectedIndex + 1 < _plan.Count;
        _binding = false;
        Validate();
    }

    private void Validate()
    {
        var first = _plan.FirstOrDefault(s => s.Action != RebaseAction.Drop);
        var problem = first is null || first.Action is RebaseAction.Fixup or RebaseAction.Squash
            ? L.Text("请先保留一个独立提交，再合并后续提交。")
            : _plan.Any(s => s.Action == RebaseAction.Reword && string.IsNullOrWhiteSpace(s.Message)) ? L.Text("请输入新的提交说明。") : null;
        var changed = !_plan.Select(s => s.Commit.Hash).SequenceEqual(_available.Take(_plan.Count).Reverse().Select(c => c.Hash))
            || _plan.Any(s => s.Action != RebaseAction.Pick);
        _dialog.IsPrimaryButtonEnabled = problem is null && changed;
        _notice.Text = problem ?? (Selected?.Action == RebaseAction.Edit
            ? L.Text("Git 将暂停在这条提交。修订完成后，在本地更改中选择继续变基。")
            : L.Text("变基会改写当前分支的提交历史。"));
    }
}
