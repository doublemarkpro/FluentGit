using FluentGit.Core;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private async Task TrackDiffLinesAsync(bool wholeHunk)
    {
        if (_repository is not { } repo || Selected is not { } commit || SelectedFile is not { } file || _patchIndex is not { } patch) return;
        var rows = _diff.Items.OfType<HistoryDiffRow>().ToList();
        var selected = _diff.SelectedItems.OfType<HistoryDiffRow>().ToList();
        var headers = patch.Hunks.ToList();
        if (headers.Count == 0) return;
        var index = selected.Count == 0 ? Math.Max(_patchPage * PatchIndex.PageSize, headers[Math.Clamp(_currentHunk, 0, headers.Count - 1)]) :
            _patchPage * PatchIndex.PageSize + rows.IndexOf(selected[0]);
        var hunk = headers.FindLastIndex(h => h <= index);
        if (hunk < 0) return;
        var after = selected.Select(r => int.TryParse(r.NewNumber, out var n) ? n : 0).Where(n => n > 0).ToArray();
        var before = selected.Select(r => int.TryParse(r.OldNumber, out var n) ? n : 0).Where(n => n > 0).ToArray();
        if (wholeHunk || selected.Count == 0 || selected.Any(r => r.Text.StartsWith("@@ ", StringComparison.Ordinal)))
        {
            var range = patch.HunkRange(hunk);
            after = range.NewStart > 0 ? [range.NewStart, range.NewEnd] : [];
            before = range.OldStart > 0 ? [range.OldStart, range.OldEnd] : [];
        }
        var version = IsStash(commit) ? await repo.StashFileRevisionAsync(commit.Hash, file.Path) : commit.Hash;
        GitLineRange? target = after.Length > 0 ? new(version, file.Path, after.Min(), after.Max()) :
            before.Length > 0 && commit.Parents.Count > 0 ? new(commit.Parents[0], file.OriginalPath ?? file.Path, before.Min(), before.Max()) : null;
        await HunkHistoryDialog.ShowAsync(XamlRoot, repo, target);
    }
}
