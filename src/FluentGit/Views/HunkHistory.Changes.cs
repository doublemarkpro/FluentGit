using Microsoft.UI.Xaml;

namespace FluentGit.Views;

public sealed partial class ChangesView
{
    private async void TrackWorkingLinesClicked(object sender, RoutedEventArgs args)
    {
        if (_repository is not { } repo || _selectedFile is not { } file || _diff == null) return;
        try
        {
            var rows = Preview.SelectedItems.OfType<ChangesPreviewRow>().ToArray();
            var lines = rows.SelectMany(r => new[] { r.First.Line, r.Second.Line }).OfType<DiffLine>().Distinct().ToArray();
            var hunk = lines.FirstOrDefault(l => l.Hunk >= 0)?.Hunk ?? _diff.Lines.FirstOrDefault(l => l.Hunk >= 0)?.Hunk;
            if (hunk == null) return;
            if (sender is Microsoft.UI.Xaml.Controls.MenuFlyoutItem { Name: nameof(TrackWorkingHunk) } ||
                lines.Length == 0 || lines.Any(l => l.Kind == DiffKind.Header))
                lines = _diff.Lines.Where(l => l.Hunk == hunk).ToArray();
            var previous = lines.Where(l => l.OldLine.HasValue).Select(l => l.OldLine!.Value).ToArray();
            var range = previous.Length == 0 ? null : await repo.WorkingLineRangeAsync(file.File, file.Staged, previous.Min(), previous.Max());
            await HunkHistoryDialog.ShowAsync(XamlRoot, repo, range, L.Text("所选范围没有对应的已提交行。可选择更改前的行或包含上下文的区块。"));
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
