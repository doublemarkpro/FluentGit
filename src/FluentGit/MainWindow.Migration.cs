using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private async Task<string?> ChooseTransferAsync(string extension, bool save, string name)
    {
        if (save)
        {
            var picker = new FileSavePicker(AppWindow.Id) { DefaultFileExtension = extension, SuggestedFileName = name + extension };
            picker.FileTypeChoices.Add(name, [extension]);
            return (await picker.PickSaveFileAsync())?.Path;
        }
        var input = new FileOpenPicker(AppWindow.Id);
        input.FileTypeFilter.Add(extension);
        return (await input.PickSingleFileAsync())?.Path;
    }

    private async Task<bool?> TransferChoiceAsync(string title, string hint, bool canExport)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Title = title, Content = hint,
            PrimaryButtonText = L.Text("导出"), IsPrimaryButtonEnabled = canExport,
            SecondaryButtonText = L.Text("导入"), CloseButtonText = L.Text("取消")
        };
        return await dialog.ShowAsync() switch { ContentDialogResult.Primary => true, ContentDialogResult.Secondary => false, _ => null };
    }

    private async Task ProfilesAsync()
    {
        if (await TransferChoiceAsync(L.Text("配置备份与导入"), L.Text("备份外观、快捷键、模板、仓库备注、分组、收藏及工作区。文件包含本机目录和模板内容，请妥善保存。不会导出凭据、构建命令或定时获取。"), true)
            is not bool save || await ChooseTransferAsync(".json", save, "FluentGit-settings") is not string path) return;
        if (save)
        {
            await Settings.ExportProfileAsync(path);
            await NoticeAsync(L.Text("配置已导出"), path);
            return;
        }
        var imported = await ClientSettings.ReadProfileAsync(path);
        if (ShortcutError(imported.Shortcuts) is { } conflict) throw new InvalidDataException(conflict);
        var summary = L.Format($"将导入 {imported.ActivityRepositories.Count} 个统计仓库和 {imported.Workspaces.Count} 个工作区。当前配置会自动备份，应用将重新启动。");
        if (!await DialogAsync(L.Text("应用备份？"), summary, L.Text("导入并重启"))) return;
        var backup = Path.Combine(ClientSettings.Folder, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
        await Settings.ExportProfileAsync(backup);
        imported.SimpleRepositories = Settings.SimpleRepositories;
        imported.RecoveryOrigins = Settings.RecoveryOrigins;
        imported.PinnedRefs = Settings.PinnedRefs;
        imported.Collapsed = Settings.Collapsed;
        imported.TraceGit = Settings.TraceGit;
        imported.PollNotifications = Settings.PollNotifications;
        imported.IncludePreviewUpdates = Settings.IncludePreviewUpdates;
        imported.Save();
        Settings = imported;
        RestartForLanguageWhenIdle();
    }

    private async Task MigrationAsync()
    {
        var repo = current?.Repository;
        if (await TransferChoiceAsync(L.Text("仓库备份与迁移"), L.Text("导出当前仓库的本地分支、标签和 HEAD，或把 .bundle 恢复到新目录。未提交的文件、储藏、远程配置、子模块和 LFS 实体需单独备份。只导入可信文件。"), repo != null)
            is not bool save) return;
        if (save && repo != null)
        {
            var snapshot = await repo.SnapshotAsync();
            if (snapshot.Changes.Count > 0 && !await DialogAsync(L.Text("工作区还有改动"), L.Text("备份只包含已提交的版本。要继续吗？"), L.Text("继续"))) return;
            if (await ChooseTransferAsync(".bundle", true, Path.GetFileName(repo.Root) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")) is not string path) return;
            BundlePreview? saved = null;
            await NetworkAsync(L.Text("导出备份"), async token => saved = await repo.BackupBundleAsync(path, token));
            await NoticeAsync(L.Text("已生成离线备份"), $"{path}\n\nSHA256\n{saved!.Sha256}");
        }
        else if (!save && await ChooseTransferAsync(".bundle", false, "Git") is string input)
        {
            BundlePreview? item = null;
            await NetworkAsync(L.Text("检查备份"), async token => item = await GitRepository.InspectBundleAsync(input, token));
            var preview = item!;
            var name = new TextBox { Header = L.Text("新目录名称"), Text = Path.GetFileNameWithoutExtension(input) };
            var mode = new CheckBox { Content = L.Text("简易模式"), IsChecked = true };
            var body = new StackPanel { Spacing = 8, Width = Math.Min(430, frame.ActualWidth - 120) };
            var info = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Text = L.Format($"{preview.Branches} 个分支 · {preview.Tags} 个标签") + "\nHEAD  " + (preview.Branch ?? preview.Head[..9]) + "\nSHA256  " + preview.Sha256 };
            body.Children.Add(info); body.Children.Add(name); body.Children.Add(mode);
            if (!await DialogAsync(L.Text("检查离线备份"), body, L.Text("选择父目录"))) return;
            var leaf = name.Text.Trim();
            if (leaf.Length == 0 || leaf.EndsWith('.') || leaf.Equals(".git", StringComparison.OrdinalIgnoreCase)
                || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) != -1) throw new ArgumentException(L.Text("请输入有效的目录名。"));
            if (await PickFolderAsync() is not string parent) return;
            string target = Path.Combine(parent, leaf);
            if (!await DialogAsync(L.Text("恢复到新目录？"), target, L.Text("恢复并打开"))) return;
            GitRepository? restored = null;
            await NetworkAsync(L.Text("恢复仓库"), async token => restored = await GitRepository.RestoreBundleAsync(preview, target, token));
            if (mode.IsChecked == true) { Settings.SimpleRepositories.Add(restored!.Root); Settings.Save(); }
            await OpenRepositoryAsync(restored!);
        }
    }
}
