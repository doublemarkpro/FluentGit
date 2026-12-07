using Microsoft.UI.Xaml;

namespace FluentGit;

public partial class App : Application
{
    private Window? window;

    public App()
    {
        UnhandledException += (_, args) => LogFailure(args.Exception);
        InitializeComponent();
    }
    private static void LogFailure(Exception error)
    {
        try
        {
            Directory.CreateDirectory(ClientSettings.Folder);
            File.WriteAllText(Path.Combine(ClientSettings.Folder,"last-error.txt"), $"{DateTimeOffset.Now:O}\n{error}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            window = new MainWindow(Environment.GetCommandLineArgs().Skip(1).FirstOrDefault());
            window.Activate();
        }
        catch (Exception e) { LogFailure(e); throw; }
    }
}
