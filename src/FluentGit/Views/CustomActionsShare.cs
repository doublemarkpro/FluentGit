using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace FluentGit.Views;

internal static partial class CustomActionsDialog
{
    private static async Task ImportAsync(XamlRoot root, GitRepository? repo, bool shared)
    {
        string? path;
        if (shared && repo != null)
        {
            path = SharedPath(repo, ".fluentgit", "custom-actions.json");
            if (!File.Exists(path)) path = SharedPath(repo, ".fork", "custom-commands.json");
            if (!File.Exists(path)) throw new FileNotFoundException(L.Text("此仓库没有 .fluentgit/custom-actions.json 或 .fork/custom-commands.json。"));
        }
        else path = await PickFileAsync(root, ".json");
        if (path is null) return;
        var incoming = CustomActionTransfer.Parse(await File.ReadAllBytesAsync(path));
        var body = Panel(root);
        body.Children.Add(new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var local = new CheckBox { Content = L.Text("仅在当前仓库使用"), IsEnabled = repo != null && !shared, IsChecked = repo != null };
        body.Children.Add(local);
        var selected = AddSelection(body, incoming.Actions);
        if (incoming.Skipped.Count > 0) body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.Text("无法转换的条目\n") + string.Join("\n", incoming.Skipped) });
        if (incoming.Actions.Count == 0 && incoming.Skipped.Count == 0) body.Children.Add(new TextBlock { Text = L.Text("操作包为空。") });
        var confirm = new ContentDialog { XamlRoot = root, Title = L.Text("导入自定义操作"), Content = Scroll(root, body),
            CloseButtonText = L.Text("取消"), PrimaryButtonText = L.Text("导入所选操作"), IsPrimaryButtonEnabled = selected.Count > 0 };
        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            CustomActionsCatalog.Import(incoming.Actions.Where((_, i) => selected[i].IsChecked == true).ToArray(), local.IsChecked == true ? repo?.Root : null);
    }

    private static async Task ExportAsync(XamlRoot root, GitRepository? repo, IReadOnlyList<CustomActionDefinition> actions, bool shared)
    {
        var body = Panel(root);
        var path = shared && repo != null ? SharedPath(repo, ".fluentgit", "custom-actions.json") : null;
        if (path != null)
            body.Children.Add(new TextBlock { Text = File.Exists(path) ? L.Format($"所选操作将替换现有文件\n{path}") : path, TextWrapping = TextWrapping.Wrap });
        var selected = AddSelection(body, actions);
        var dialog = new ContentDialog { XamlRoot = root, Title = shared ? L.Text("保存仓库共享操作") : L.Text("导出自定义操作"), Content = Scroll(root, body),
            PrimaryButtonText = shared ? L.Text("写入仓库") : L.Text("选择保存位置…"), CloseButtonText = L.Text("取消") };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var subset = actions.Where((_, i) => selected[i].IsChecked == true).ToArray();
        if (subset.Length == 0) return;
        if (path == null)
        {
            var picker = new FileSavePicker(root.ContentIslandEnvironment.AppWindowId)
                { SuggestedFileName = "custom-actions.json", DefaultFileExtension = ".json", SettingsIdentifier = "custom-action-export" };
            picker.FileTypeChoices.Add(L.Text("FluentGit 操作包"), [".json"]);
            path = (await picker.PickSaveFileAsync())?.Path;
            if (path == null) return;
        }
        else path = SharedPath(repo!, ".fluentgit", "custom-actions.json");
        await WritePackageAsync(path, CustomActionTransfer.Export(subset, repo?.Root));
    }

    private static List<CheckBox> AddSelection(StackPanel body, IReadOnlyList<CustomActionDefinition> actions)
    {
        var boxes = new List<CheckBox>();
        foreach (var action in actions)
        {
            var check = new CheckBox { Content = action.Name, IsChecked = true };
            var details = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160,
                Text = (action.Kind == CustomActionKind.Git ? "git" : action.Program) + "\n" + string.Join("\n", action.Arguments) };
            var expand = new Expander { Header = L.Text("查看命令与参数"), Content = details, HorizontalAlignment = HorizontalAlignment.Stretch };
            body.Children.Add(check); body.Children.Add(expand); boxes.Add(check);
        }
        return boxes;
    }

    internal static string SharedPath(GitRepository repo, string directory, string name)
    {
        if (repo.IsBare) throw new InvalidOperationException(L.Text("仓库共享操作需要工作树。"));
        var folder = new DirectoryInfo(Path.Combine(repo.Root, directory));
        var file = new FileInfo(Path.Combine(folder.FullName, name));
        foreach (var info in new FileSystemInfo[] { folder, file })
            if (info.LinkTarget != null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException(L.Text("共享操作路径包含链接或重解析点。"));
        return file.FullName;
    }

    internal static async Task WritePackageAsync(string destination, byte[] data)
    {
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(destination)!).FullName;
        var temp = Path.Combine(folder, $".fluentgit-{Guid.NewGuid():N}.tmp");
        try { await File.WriteAllBytesAsync(temp, data); File.Move(temp, destination, true); }
        finally { File.Delete(temp); }
    }
}
