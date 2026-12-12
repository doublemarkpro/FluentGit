using FluentGit.Views;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private Task BuildMatrixAsync() => current is not { } session ? Task.CompletedTask :
        new EngineeringDialogs(this, frame.XamlRoot, frame.ActualTheme).MatrixAsync(session.Repository);
}
