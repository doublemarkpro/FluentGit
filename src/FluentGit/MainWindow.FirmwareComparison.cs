using FluentGit.Views;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private Task CompareFirmwareAsync()
    {
        ProfessionalPane.CompareFirmware(frame);
        return Task.CompletedTask;
    }
}
