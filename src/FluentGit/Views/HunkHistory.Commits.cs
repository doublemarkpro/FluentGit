using FluentGit.Core;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private async Task TrackDiffLinesAsync(bool wholeHunk)
    {
        if (_repository is not { } repo || Selected is not { } commit || SelectedFile is not { } file || _patch == null) return;
        var rows = _diff.Items.OfType<HistoryDiffRow>().ToList();
        var selected = _diff.SelectedItems.OfType<HistoryDiffRow>().ToList();
        var headers = rows.Select((row, index) => (row, index)).Where(x => x.row.Text.StartsWith("@@ ", StringComparison.Ordinal)).Select(x => x.index).ToList();
        if (headers.Count == 0) return;
        var index = selected.Count == 0 ? headers[Math.Clamp(_currentHunk, 0, headers.Count - 1)] : rows.IndexOf(selected[0]);
        var hunk = headers.FindLastIndex(h => h <= index);
        if (hunk < 0) return;
        var last = hunk + 1 < headers.Count ? headers[hunk + 1] : rows.Count;
        if (wholeHunk || selected.Count == 0 || selected.Any(r => r.Text.StartsWith("@@ ", StringComparison.Ordinal)))
            selected = rows.GetRange(headers[hunk] + 1, last - headers[hunk] - 1);
        var after = selected.Select(r => int.TryParse(r.NewNumber, out var n) ? n : 0).Where(n => n > 0).ToArray();
        var before = selected.Select(r => int.TryParse(r.OldNumber, out var n) ? n : 0).Where(n => n > 0).ToArray();
        var version = IsStash(commit) ? await repo.StashFileRevisionAsync(commit.Hash, file.Path) : commit.Hash;
        GitLineRange? target = after.Length > 0 ? new(version, file.Path, after.Min(), after.Max()) :
            before.Length > 0 && commit.Parents.Count > 0 ? new(commit.Parents[0], file.OriginalPath ?? file.Path, before.Min(), before.Max()) : null;
        await HunkHistoryDialog.ShowAsync(XamlRoot, repo, target);
    }
}
