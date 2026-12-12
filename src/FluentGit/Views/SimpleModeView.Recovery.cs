using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private string? ReturnBranch(RepositorySnapshot snapshot) =>
        window.Settings.RecoveryOrigins.TryGetValue(repo.Root, out var entry) &&
        entry?.RecoveryBranch == snapshot.Branch && !snapshot.Detached ? entry.OriginalBranch : null;

    private Task ReturnAsync(RepositorySnapshot snapshot, string original) => mutate(L.Text("返回原分支"), async () =>
    {
        var branch = snapshot.Branches.FirstOrDefault(b => !b.Remote && b.Name == original);
        if (branch == null) throw new InvalidOperationException(L.Text("原分支已改变，请在专业模式中选择分支。"));
        if (snapshot.Changes.Count != 0)
            throw new InvalidOperationException(L.Text("请先保存或处理本机改动，再返回原分支。"));
        if (!await window.DialogAsync(L.Text("返回原分支"), original + "  ·  " + branch.Hash[..9] + "\n\n" +
            L.Text("已找回的分支及其新版本会保留，可在专业模式中再次打开。"), L.Text("返回原分支"))) return;
        await repo.ReturnFromRecoveryAsync(snapshot, original);
        window.Settings.RecoveryOrigins.Remove(repo.Root);
        window.Settings.Save();
        tab = "history";
    });

    private static string FileCount(int count) => count == 1 ? L.Text("1 个文件") : L.Format($"{count} 个文件");

    private async Task RecoverAsync(string version)
    {
        string? open = null;
        await mutate(L.Text("找回版本"), async () =>
        {
            var review = await repo.ReviewRecoveryAsync(version);
            var change = review.Comparison;
            var title = L.Text("找回版本");
            var files = H.List(H.FileTemplate());
            files.ItemsSource = change.Files.Select(f => new HistoryFileRow(f.Path, f.Status, f.OriginalPath)).ToArray();
            var viewer = new Border();
            var area = H.Grid(H.Star(34), H.Star(66));
            area.ColumnSpacing = 8;
            area.Height = Math.Clamp(XamlRoot.Size.Height * .34, 156, 315);
            Place(area, H.Card(files));
            Place(area, H.Card(viewer), column: 1);
            files.SelectionChanged += async (_, _) =>
            {
                if (files.SelectedIndex < 0) return;
                var file = change.Files[files.SelectedIndex];
                await PreviewAsync(viewer, file.Path, token => repo.ComparisonDiffAsync(change, file, token));
            };
            var panel = new StackPanel { Width = Math.Clamp(XamlRoot.Size.Width - 132, 325, 780), Spacing = 9,
                Margin = new(0, 0, 12, 0) };
            panel.Children.Add(Label(L.Text("本机版本") + "  " + change.LeftHash[..9] + "   →   " +
                L.Text("找回版本") + "  " + change.RightHash[..9] + "   ·   " + FileCount(change.Files.Count), 14, Ink, true));
            if (change.Files.Count > 0) panel.Children.Add(area);
            else panel.Children.Add(Hint(L.Text("两个版本中的文件相同。")));
            var destination = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            destination.Items.Add(L.Text("在新目录打开副本，保留当前工作"));
            if (review.CanSwitch) destination.Items.Add(L.Text("在当前目录切换到恢复分支"));
            destination.SelectedIndex = 0;
            Chrome.Name(destination, title);
            panel.Children.Add(destination);
            var field = H.Grid(H.Star(), H.Auto);
            field.ColumnSpacing = 8;
            var folderName = Path.GetFileName(repo.Root) + "-" + review.Branch.Replace('/', '-');
            var path = new TextBox { Text = Path.Combine(Path.GetDirectoryName(repo.Root) ?? repo.Root, folderName),
                PlaceholderText = L.Text("新目录") };
            Chrome.Name(path, L.Text("新目录"));
            Place(field, path);
            Place(field, IconButton(L.Text("选择上级目录"), "\uE8B7", async (_, _) =>
                await window.RunAsync(L.Text("选择上级目录"), async () =>
                {
                    if (await window.PickFolderAsync() is string folder) path.Text = Path.Combine(folder, folderName);
                })), column: 1);
            panel.Children.Add(field);
            var details = Label("", 13, Muted);
            details.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(details);
            var dialog = new ContentDialog
            {
                Title = title, Content = panel, XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close
            };
            dialog.Resources["ContentDialogMaxWidth"] = 875d;
            void UpdateDestination()
            {
                bool copy = destination.SelectedIndex == 0;
                field.Visibility = copy ? Visibility.Visible : Visibility.Collapsed;
                dialog.PrimaryButtonText = copy ? L.Text("创建并打开副本") : L.Text("切换到恢复分支");
                dialog.IsPrimaryButtonEnabled = !copy || Path.IsPathFullyQualified(path.Text.Trim());
                details.Text = (copy
                    ? L.Text("副本只含已保存的文件，与原仓库共享历史。当前目录不变。")
                    : L.Text("当前目录的文件会切换到所选版本。原分支及后续提交都会保留。"))
                    + "\n" + L.Text("新分支") + "  " + review.Branch;
            }
            path.TextChanged += (_, _) => UpdateDestination();
            destination.SelectionChanged += (_, _) => UpdateDestination();
            UpdateDestination();
            if (change.Files.Count > 0) files.SelectedIndex = 0;
            try { if (await dialog.ShowAsync() != ContentDialogResult.Primary) return; }
            finally { preview?.Cancel(); }
            var newFolder = destination.SelectedIndex == 0 ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Text.Trim())) : null;
            await repo.RecoverVersionAsync(review, newFolder);
            if (newFolder != null)
            {
                window.Settings.SimpleRepositories.Add(newFolder);
                window.Settings.Save();
                open = newFolder;
            }
            else
            {
                string original = state != null ? ReturnBranch(state) ?? review.OriginalBranch : review.OriginalBranch;
                window.Settings.RecoveryOrigins[repo.Root] = new(review.Branch, original);
                window.Settings.Save();
                tab = "history";
            }
        });
        if (open != null) await window.OpenAsync(open);
    }
}
