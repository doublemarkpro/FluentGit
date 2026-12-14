using FluentGit.Core;
using FluentGit.Views;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private Task ImportFirmwareBatchAsync() => current == null ? Task.CompletedTask :
        new EngineeringDialogs(this, frame.XamlRoot, frame.ActualTheme).BatchAsync(current.Repository);

    private Task MigrateFirmwareAsync() => current == null ? Task.CompletedTask :
        new EngineeringDialogs(this, frame.XamlRoot, frame.ActualTheme).MigrationAsync(current.Repository);

    private Task OpenSourceArchiveAsync() => current is not { } session ? Task.CompletedTask :
        new EngineeringDialogs(this, frame.XamlRoot, frame.ActualTheme).SourceAsync(session.Repository);

    private Task OpenEngineeringBuildAsync() => current is not { } session ? Task.CompletedTask :
        new EngineeringDialogs(this, frame.XamlRoot, frame.ActualTheme).BuildAsync(session.Repository);

    private async Task OpenFirmwareCatalogAsync()
    {
        var dialogs = new EngineeringDialogs(this, frame.XamlRoot, frame.ActualTheme);
        if (await dialogs.CatalogAsync(current?.Repository) is not { } entry) return;
        var repo = await GitRepository.OpenAsync(entry.Root);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(repo.Root), Path.TrimEndingDirectorySeparator(entry.Root),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("此目录已不是仓库根目录。"));
        await repo.ResolveCommitAsync(entry.Manifest.Commit);
        await OpenRepositoryAsync(repo);
        if (current is { } session && string.Equals(session.Repository.Root, repo.Root, StringComparison.OrdinalIgnoreCase))
            await session.ShowCommitAsync(entry.Manifest.Commit);
    }
}
