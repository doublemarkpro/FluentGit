using Microsoft.UI.Xaml;

namespace FluentGit.Views;

public sealed partial class ChangesView
{
    internal string? SelectedChangePath => _selectedFile?.File.Path;

    private async void CustomFileActionClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedChangePath is { } path)
            await WriteAsync(repo => CustomActionsDialog.RunAsync(XamlRoot, repo, path));
    }
}
