using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

public static class WorktreeDialog
{
    public static async Task<string?> ShowAsync(XamlRoot root, GitRepository repo, Func<string,Task>? created = null)
    {
        while (true)
        {
            var trees = await repo.WorktreesAsync();
            var list = new ListView { MaxHeight = 300, SelectionMode = ListViewSelectionMode.Single };
            Name(list, "已注册的工作树");
            foreach (var tree in trees)
            {
                var row = new StackPanel { Spacing = 2, Padding = new(0, 3, 0, 3) };
                var state = tree.Current ? "当前" : tree.Main ? "主工作树" : "";
                if (tree.Locked) state += " · 已锁定";
                if (tree.Prunable) state += " · 目录缺失";
                var title = tree.Branch ?? (tree.Bare ? "裸仓库" : "分离的 HEAD");
                row.Children.Add(Label(state.Length == 0 ? title : title + "  " + state.TrimStart(' ', '·'), 14, Ink, true));
                row.Children.Add(Label(tree.Path, 12, Muted));
                var item = new ListViewItem { Content = row, Tag = tree, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Name(item, title + " " + state + " " + tree.Path);
                ToolTipService.SetToolTip(item, tree.Path + (tree.Reason.Length > 0 ? "\n" + tree.Reason : ""));
                list.Items.Add(item);
            }
            var fields = new StackPanel { Spacing = 10 }; fields.Children.Add(list);
            var dialog = SyncDialog.Form(root, "工作树", fields, "打开");
            dialog.CloseButtonText = "关闭"; dialog.SecondaryButtonText = "新建工作树";
            GitWorktree? Selected() => (list.SelectedItem as ListViewItem)?.Tag as GitWorktree;
            bool remove = false;
            var delete = Button("移除选中的工作树…", "\uE74D", (_, _) => { remove = true; dialog.Hide(); });
            fields.Children.Add(delete);
            void Validate()
            {
                var tree = Selected();
                dialog.IsPrimaryButtonEnabled = tree is { Bare: false, Prunable: false } && Directory.Exists(tree.Path);
                delete.IsEnabled = tree is { Current: false, Main: false, Locked: false, Bare: false };
            }
            list.SelectionChanged += (_, _) => Validate(); list.SelectedIndex = 0; Validate();
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary && Selected() is { } selected) return selected.Path;
            if (result == ContentDialogResult.Secondary)
            {
                var path = await CreateAsync(root, repo);
                if (path != null && created != null) await created(path);
                return path;
            }
            if (!remove || Selected() is not { } removing) return null;
            var confirm = new ContentDialog { XamlRoot = root, Title = "移除工作树", CloseButtonText = "取消",
                PrimaryButtonText = "移除目录", DefaultButton = ContentDialogButton.Close,
                Content = $"Git 将移除以下工作树目录及其中被忽略的文件。分支会保留。\n\n{removing.Path}" };
            if (await confirm.ShowAsync() == ContentDialogResult.Primary) await repo.RemoveWorktreeAsync(removing);
        }
    }

    public static async Task<string?> CreateAsync(XamlRoot root, GitRepository repo, string startRef = "HEAD")
    {
        var state = await repo.SnapshotAsync();
        if (!state.HasHead && state.Branches.Count == 0 && state.Tags.Count == 0) throw new InvalidOperationException("请先创建或获取提交，再添加工作树。");
        if (startRef == "HEAD" && repo.IsBare && state.HasHead && !state.Detached) startRef = "refs/heads/" + state.Branch;
        if (startRef == "HEAD" && !state.HasHead) startRef = state.Branches.FirstOrDefault(b => !b.Remote) is { } first
            ? "refs/heads/" + first.Name : state.Branches.FirstOrDefault() is { } tracking ? "refs/remotes/" + tracking.Name : "refs/tags/" + state.Tags[0];
        var trees = await repo.WorktreesAsync();
        var refs = state.Branches.Select(b => (b.Remote ? "refs/remotes/" : "refs/heads/") + b.Name)
            .Concat(state.Tags.Select(t => "refs/tags/" + t)).Prepend("HEAD").ToArray();
        var source = SyncDialog.Search("起点分支、标签或提交", () => refs);
        source.Text = startRef;
        var mode = new ComboBox { Header = "检出方式", ItemsSource = new[] { "检出现有本地分支", "创建新分支", "分离 HEAD" },
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var branch = new TextBox { Header = "新分支名称" };
        var destination = new TextBox { Header = "工作树目录", PlaceholderText = "选择空目录，或输入新目录的路径" };
        var locationError = Label("", 12, Muted);
        locationError.Visibility = Visibility.Collapsed; locationError.TextWrapping = TextWrapping.Wrap;
        var location = new Grid { ColumnSpacing = 6 }; location.ColumnDefinitions.Add(StarCol()); location.ColumnDefinitions.Add(AutoCol());
        Place(location, destination);
        var browse = IconButton("选择工作树目录", "\uE838", async (_, _) =>
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(root.ContentIslandEnvironment.AppWindowId) { SettingsIdentifier = "new-worktree" };
                if (await picker.PickSingleFolderAsync() is { } folder) destination.Text = folder.Path;
                locationError.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { locationError.Text = ex.Message; locationError.Visibility = Visibility.Visible; }
        });
        browse.VerticalAlignment = VerticalAlignment.Bottom; Place(location, browse, column: 1);
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(source); fields.Children.Add(mode); fields.Children.Add(branch); fields.Children.Add(location); fields.Children.Add(locationError);
        var dialog = SyncDialog.Form(root, "新建工作树", fields, "创建并打开");
        string? previousStart = null;
        void Defaults()
        {
            var start = source.Text;
            if (start == previousStart) return;
            previousStart = start;
            var local = state.Branches.FirstOrDefault(b => !b.Remote && (start == "refs/heads/" + b.Name || start == b.Name));
            var remote = state.Branches.FirstOrDefault(b => b.Remote && start == "refs/remotes/" + b.Name);
            mode.SelectedIndex = local is not null ? (trees.Any(t => t.Branch == local.Name) ? 1 : 0) :
                remote is not null || start == "HEAD" ? 1 : 2;
            if (remote is not null)
            {
                var owner = state.Remotes.Where(r => remote.Name.StartsWith(r + "/", StringComparison.Ordinal)).MaxBy(r => r.Length);
                if (owner is not null) branch.Text = remote.Name[(owner.Length + 1)..];
            }
        }
        void Validate()
        {
            var newBranch = mode.SelectedIndex == (int)WorktreeMode.NewBranch;
            branch.Visibility = newBranch ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = source.Text.Trim().Length > 0 && destination.Text.Trim().Length > 0 &&
                (!newBranch || branch.Text.Trim().Length > 0);
        }
        source.TextChanged += (_, _) => { Defaults(); Validate(); };
        mode.SelectionChanged += (_, _) => Validate();
        branch.TextChanged += (_, _) => Validate(); destination.TextChanged += (_, _) => Validate();
        Defaults(); Validate();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var path = Path.GetFullPath(destination.Text.Trim(), repo.Root);
        await repo.CreateWorktreeAsync(path, source.Text.Trim(), (WorktreeMode)mode.SelectedIndex, branch.Text.Trim());
        return path;
    }
}
