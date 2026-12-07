using FluentGit.Core;
using Microsoft.UI.Xaml;

namespace FluentGit.Views;

public sealed partial class ChangesView
{
    private static bool IsImage(ChangesFileRow row) => ImageComparisonView.Supports(row.File.Path) ||
        ImageComparisonView.Supports(row.File.OriginalPath);

    private async Task ShowImageComparisonAsync(GitRepository repo, ChangesFileRow row, CancellationToken token)
    {
        var versions = await repo.WorkingImagesAsync(row.File, row.Staged, token);
        token.ThrowIfCancellationRequested();
        var (before, after) = row.File.Conflict ? ("我方（ours）", "对方（theirs）")
            : row.Staged ? ("当前提交（HEAD）", "暂存区") : ("暂存区", "工作区");
        var pair = await ImageComparisonView.CreateAsync(versions, before, after, token);
        token.ThrowIfCancellationRequested();
        ImagePreview.Content = pair;
        ImagePreview.Visibility = Visibility.Visible;
        PreviewEmpty.Visibility = Visibility.Collapsed;
    }
}
