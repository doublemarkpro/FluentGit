using Microsoft.UI.Xaml;

namespace FluentGit.Views;

public sealed partial class ChangesView
{
    private void OpenWorkingEditorClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is not { } row || _repository is not { } repo) return;
        try { ExternalTools.OpenWorking(repo, row.File.Path); }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void ExternalDiffClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is not { } row || _repository is not { } repo) return;
        try { await ExternalTools.DiffWorkingAsync(repo, row.File, row.Staged); }
        catch (Exception ex) { if (_repository == repo) ShowError(ex); }
    }
    private async void ExternalMergeClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedFile is { File.Conflict: true } row)
            await WriteAsync(repo => ExternalTools.MergeWorkingAsync(repo, row.File.Path));
    }
}
