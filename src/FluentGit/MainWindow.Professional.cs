using FluentGit.Views;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private Task GlobalSearchAsync()
    {
        var opened = sessions.Select(s => s.Repository.Root).ToArray();
        var activity = Settings.ActivityRepositories.Where(p => p.Value.Selected).Select(p => p.Key).ToArray();
        ProfessionalPane.Global(frame, opened, activity, recent.Paths.ToArray());
        return Task.CompletedTask;
    }

    private Task FileTimelineAsync()
    {
        if (current is { } page) ProfessionalPane.Timeline(frame, page.Repository);
        return Task.CompletedTask;
    }

    private Task BranchComparisonAsync()
    {
        if (current is { } page) ProfessionalPane.Branches(frame, page.Repository);
        return Task.CompletedTask;
    }

    private Task BinaryCompareAsync()
    {
        ProfessionalPane.Binary(frame);
        return Task.CompletedTask;
    }

    private Task ConvertEncodingAsync()
    {
        if (current is { } page) ProfessionalPane.ConvertFiles(frame, page.Repository);
        return Task.CompletedTask;
    }
}
