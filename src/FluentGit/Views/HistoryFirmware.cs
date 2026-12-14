using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.System;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    internal Func<GitCommit, Task>? AttachFirmware { get; set; }
    private readonly Button _firmwareToggle = new() { Padding = new(8, 3, 8, 3) };
    private readonly Border _changesPane = new() { BorderBrush = Stroke, BorderThickness = new(0, 1, 0, 0) };
    private readonly ScrollViewer _firmwarePane = new() { Visibility = Visibility.Collapsed };
    private Dictionary<string, EngineeringEntry[]> _firmware = new();
    private bool _firmwareOnly;
    private long _firmwareRevision = -1;
    private string? _firmwareRoot;

    private async Task ReadFirmwareAsync(GitRepository repo, CancellationToken token)
    {
        long revision = EngineeringCatalog.Revision;
        if (_firmwareRoot == repo.Root && revision == _firmwareRevision) return;
        try
        {
            var entries = await new EngineeringCatalog(ClientSettings.Folder).EntriesAsync(token);
            token.ThrowIfCancellationRequested();
            _firmware = entries.Where(e => EngineeringCatalog.SameRepo(e.Root, repo.Root))
                .GroupBy(e => e.Manifest.Commit).ToDictionary(g => g.Key, g => g.ToArray());
            _firmwareRoot = repo.Root;
            _firmwareRevision = revision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An inaccessible profile must not block browsing the Git history.
            _firmware.Clear();
            _firmwareRoot = null;
        }
    }

    internal Task RefreshFirmwareAsync() => _repository == null || _firmwareRevision == EngineeringCatalog.Revision
        ? Task.CompletedTask : QueryAsync(reset: true, keepExtent: true);

    private async Task AttachAsync(GitCommit commit)
    {
        if (AttachFirmware == null) return;
        await AttachFirmware(commit);
        await RefreshFirmwareAsync();
        if (Selected?.Hash == commit.Hash) DisplayFirmware(commit, true);
    }

    private void DisplayFirmware(GitCommit commit, bool open)
    {
        var entries = _firmware.GetValueOrDefault(commit.Hash) ?? [];
        var count = entries.Sum(e => e.Manifest.Artifacts.Length);
        _firmwareToggle.Content = open ? L.Text("文件更改") : L.Text("固件") + $" ({count})";
        _changesPane.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        _firmwarePane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _firmwarePane.Content = null;
        if (!open) return;
        var body = new StackPanel { Spacing = 8, Padding = new(14, 8, 22, 16) };
        _firmwarePane.Content = body;
        var add = Chrome.Button(L.Text("关联已有固件…"), "\uE710", async (_, _) => await GuardAsync(() => AttachAsync(commit)));
        add.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(add);
        if (entries.Length == 0) body.Children.Add(Text(L.Text("此提交尚未关联固件。"), foreground: Muted));
        foreach (var entry in entries)
        {
            var manifest = entry.Manifest;
            var row = Grid(Star(), Auto);
            var caption = Text(string.Join("  ·  ", new[] { manifest.Version, manifest.Target, EngineeringCatalog.Origin(manifest),
                manifest.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") }.Where(v => v.Length > 0)), 14, true);
            ToolTipService.SetToolTip(caption, entry.Package.DirectoryPath);
            Put(row, caption);
            Put(row, Chrome.Button(L.Text("打开目录"), "\uE8B7", async (_, _) => await GuardAsync(async () =>
            {
                if (_repository is { } repo) await repo.VerifyFirmwareAsync(entry.Package.DirectoryPath);
                await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(entry.Package.DirectoryPath));
            })), col: 1);
            body.Children.Add(row);
            foreach (var map in entry.Memory)
                body.Children.Add(Text($"{map.MapFile}   ·   Flash {map.Flash:N0} B   ·   RAM {map.Ram:N0} B", 12, true, Accent));
            foreach (var file in manifest.Artifacts)
            {
                var line = Text($"{file.Name}    {file.Bytes:N0} B     SHA256  {file.Sha256}", 12, foreground: Muted);
                line.IsTextSelectionEnabled = true;
                ToolTipService.SetToolTip(line, line.Text);
                body.Children.Add(line);
            }
        }
    }
}
