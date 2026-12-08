using Microsoft.UI.Xaml;

namespace FluentGit;

public partial class App : Application
{
    private Window? window;

    public App()
    {
        UnhandledException += (_, args) => LogFailure(args.Exception);
        string language = ClientSettings.Load().Language == "en-US" ? "en-US" : "zh-CN";
        FluentGit.Core.LocalizedText.SetLanguage(language);
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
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
            Chrome.InstallAccentResources();
            UiText.Install();
            string[] arguments = Environment.GetCommandLineArgs()[1..];
            window = arguments is ["--restore-tabs", var index, .. var paths] && int.TryParse(index, out var selected)
                ? new MainWindow(null, paths, selected)
                : new MainWindow(arguments.FirstOrDefault());
            window.Activate();
        }
        catch (Exception e) { LogFailure(e); throw; }
    }
}
