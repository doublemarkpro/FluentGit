using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

[Bindable]
public sealed class HistoryReferenceChoice(string fullName)
{
    public string FullName { get; } = fullName;
    public string Label => FullName.StartsWith("refs/heads/", StringComparison.Ordinal) ? L.Text("本地分支   ") + FullName[11..] :
        FullName.StartsWith("refs/tags/", StringComparison.Ordinal) ? L.Text("标签   ") + FullName[10..] :
        FullName.EndsWith('/') ? L.Text("整个远程   ") + FullName[13..^1] : L.Text("远程分支   ") + FullName[13..];
}

public sealed partial class HistoryView
{
    private string? _displayRepository;

    private async Task LoadGraphDisplayAsync(GitRepository repository, CancellationToken token)
    {
        if (_displayRepository == repository.Root) return;
        var saved = await repository.ReadGraphDisplayAsync(token);
        if (_repository != repository) return;
        _displayRepository = repository.Root;
        _includeTags = saved.IncludeTags;
        _includeStashes = saved.IncludeStashes;
        _includeReflog = saved.IncludeReflog;
        _firstParent = saved.FirstParent;
        _activeBranchOnly = saved.ActiveBranchOnly;
        _foldDefault = saved.FoldMerges;
        _foldOverrides.Clear();
        _foldOverrides.UnionWith(saved.FoldExceptions ?? []);
        _verticalLayout = saved.VerticalHistory;
        ShowInspector(!saved.DetailsCollapsed);
    }

    private Task SaveGraphDisplayAsync()
    {
        if (_repository is not { } repo || _displayRepository != repo.Root) return Task.CompletedTask;
        return repo.SaveGraphDisplayAsync(new GraphDisplaySettings
        {
            IncludeTags = _includeTags, IncludeStashes = _includeStashes, IncludeReflog = _includeReflog, FirstParent = _firstParent,
            ActiveBranchOnly = _activeBranchOnly, DetailsCollapsed = _detailsCard.Visibility != Visibility.Visible, VerticalHistory = _verticalLayout,
            FoldMerges = _foldDefault, FoldExceptions = _foldOverrides.Order(StringComparer.Ordinal).ToArray()
        });
    }

    public async Task ManageReferenceVisibilityAsync()
    {
        if (_repository is not { } repo) return;
        var choicesTask = repo.GraphFilterChoicesAsync();
        var hiddenTask = repo.HiddenGraphRefsAsync();
        await Task.WhenAll(choicesTask, hiddenTask);
        if (repo != _repository) return;
        var original = hiddenTask.Result;
        var draft = original.ToHashSet(StringComparer.Ordinal);
        var all = choicesTask.Result.Concat(original).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(name => new HistoryReferenceChoice(name)).ToList();
        var search = new TextBox { PlaceholderText = L.Text("查找本地分支、远程或标签") };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, DisplayMemberPath = nameof(HistoryReferenceChoice.Label),
            Height = Math.Clamp(ActualHeight * .45, 160, 345), IsMultiSelectCheckBoxEnabled = true };
        bool loading = false;
        void Bind()
        {
            loading = true;
            try
            {
                var rows = all.Where(c => c.Label.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                list.ItemsSource = rows;
                foreach (var r in rows.Where(c => draft.Contains(c.FullName))) list.SelectedItems.Add(r);
            }
            finally { loading = false; }
        }
        list.SelectionChanged += (_, args) =>
        {
            if (loading) return;
            foreach (var choice in args.AddedItems.OfType<HistoryReferenceChoice>()) draft.Add(choice.FullName);
            foreach (var choice in args.RemovedItems.OfType<HistoryReferenceChoice>()) draft.Remove(choice.FullName);
        };
        search.TextChanged += (_, _) => Bind();
        var clear = new Button { Content = L.Text("全部显示"), HorizontalAlignment = HorizontalAlignment.Left };
        clear.Click += (_, _) => { draft.Clear(); Bind(); };
        var panel = new StackPanel { Spacing = 10, Width = Math.Clamp(ActualWidth - 90, 220, 450) };
        panel.Children.Add(new TextBlock { Text = L.Text("勾选要从全部引用图中隐藏的项目。选择整个远程会隐藏其下所有分支。"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(search); panel.Children.Add(list); panel.Children.Add(clear);
        Bind();
        var dialog = new ContentDialog { Title = L.Text("提交图引用筛选"), Content = panel, PrimaryButtonText = L.Text("应用"), CloseButtonText = L.Text("取消"),
            XamlRoot = XamlRoot, DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || repo != _repository) return;
        var changes = draft.Except(original).Concat(original.Except(draft));
        await repo.SetGraphVisibilityAsync(changes.ToDictionary(n => n, n => !draft.Contains(n), StringComparer.Ordinal));
        await QueryAsync(reset: true);
    }
}
