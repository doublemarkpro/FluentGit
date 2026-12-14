using FluentGit.Core;
using FluentGit.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private Task OpenFirmwareReleaseAsync() => AttachFirmwareAsync(null);

    internal async Task AttachFirmwareAsync(GitCommit? selected)
    {
        if (current is not { } session) return;
        var repo = session.Repository;
        var snapshot = await repo.SnapshotAsync();
        var commits = await repo.HistoryAsync(take: 100, includeStashes: false);
        var head = snapshot.HasHead ? await repo.PinFirmwareSourceAsync("HEAD") : null;
        if (current != session) return;
        var editor = new FirmwareDialog(this, frame.XamlRoot, repo, snapshot, commits, head, selected);
        if (await editor.OpenAsync() is not { } package) return;

        var manifest = package.Manifest;
        var body = new StackPanel { Spacing = 9, Margin = new(0, 0, 12, 0) };
        void Detail(string text, bool emphasis = false)
        {
            var line = Label(text, emphasis ? 14 : 12, emphasis ? Ink : Muted, emphasis);
            line.IsTextSelectionEnabled = true;
            line.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(line);
        }
        Detail(string.Join("  ·  ", new[] { manifest.Project, manifest.Version, manifest.Target }.Where(s => s.Length > 0)), true);
        Detail(manifest.Commit);
        Detail(package.HasLocalTag ? L.Text("本地标签与源码提交一致。") : L.Text("本地尚无此标签，发布前请在上方提交上创建并推送标签。"));
        Detail(package.DirectoryPath);
        Detail(editor.CatalogStatus);
        Detail(L.Text("编译产物与 SHA256"), true);
        var list = new StackPanel { Spacing = 6 };
        foreach (var file in manifest.Artifacts)
        {
            var name = Label($"{file.Name}  ·  {file.Bytes:N0} B", 13, Ink, true);
            name.TextWrapping = TextWrapping.Wrap;
            list.Children.Add(name);
            var value = Label(file.Sha256, 12, Muted);
            value.IsTextSelectionEnabled = true;
            value.TextWrapping = TextWrapping.Wrap;
            list.Children.Add(value);
        }
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 155, Padding = new(0, 0, 12, 0) });
        Detail(L.Text("仅完成本机校验。请核对实际编译来源，再手动上传产物、manifest.json 和 SHA256SUMS。"));
        if (snapshot.Remotes.Contains("origin") && await repo.FirmwareReleasePageAsync("origin") is { } link)
            body.Children.Add(new HyperlinkButton { NavigateUri = link, Content = L.Text("在 GitHub 打开新建发布页") });
        var result = SyncDialog.Form(frame.XamlRoot, L.Text("固件目录校验通过"), body, L.Text("打开目录"));
        result.CloseButtonText = L.Text("关闭");
        if (await result.ShowAsync() == ContentDialogResult.Primary)
            await Launcher.LaunchFolderAsync(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(package.DirectoryPath));
    }
}
