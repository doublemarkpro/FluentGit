using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private Grid? _images;

    private async Task ShowImagesAsync(GitRepository repo, GitCommit commit, HistoryFileRow file, string version, CancellationToken token)
    {
        var parent = commit.Parents.FirstOrDefault();
        var previous = parent == null || file.Mark == "A"
            ? Task.FromResult<byte[]?>(null) : repo.ImageBytesAsync(parent, file.OriginalPath ?? file.Path, token);
        var current = file.Mark == "D" ? Task.FromResult<byte[]?>(null) : repo.ImageBytesAsync(version, file.Path, token);
        await Task.WhenAll(previous, current);
        token.ThrowIfCancellationRequested();
        var versions = new GitImageComparison(new(previous.Result, file.Mark == "A" || parent == null), new(current.Result, file.Mark == "D"));
        var pair = await ImageComparisonView.CreateAsync(versions, L.Text("更改前"), L.Text("更改后"), token);
        _images = pair;
        _diffEmpty.Visibility = Visibility.Collapsed;
        Put(_preview, pair);
    }

}
