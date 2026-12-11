using System.Diagnostics;
using System.Text.Json;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace FluentGit.Views;

internal static class ExternalTools
{
    private sealed record Settings(string Editor = "", string DiffTool = "", string MergeTool = "");
    private static string SettingsFile => Path.Combine(ClientSettings.Folder, "external-tools.json");
    private static string DefaultEditor => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
    private static Settings Read()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(SettingsFile)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal static async Task ConfigureAsync(XamlRoot root)
    {
        var settings = Read();
        var editor = new TextBox { Header = L.Text("文本编辑器（.exe）"), Text = settings.Editor, PlaceholderText = DefaultEditor };
        var browse = new Button { Content = L.Text("选择程序…"), HorizontalAlignment = HorizontalAlignment.Left };
        var diff = new TextBox { Header = L.Text("差异工具名称"), Text = settings.DiffTool, PlaceholderText = L.Text("使用 Git 的 diff.tool") };
        var merge = new TextBox { Header = L.Text("合并工具名称"), Text = settings.MergeTool, PlaceholderText = L.Text("使用 Git 的 merge.tool") };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var fields = new StackPanel { Spacing = 9, MinWidth = Math.Min(root.Size.Width * .55, 390) };
        fields.Children.Add(editor); fields.Children.Add(browse); fields.Children.Add(diff); fields.Children.Add(merge); fields.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = root, Title = L.Text("外部工具"), PrimaryButtonText = L.Text("保存"), CloseButtonText = L.Text("取消"),
            DefaultButton = ContentDialogButton.Primary, Content = fields };
        browse.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId) { SettingsIdentifier = "external-editor" };
                picker.FileTypeFilter.Add(".exe");
                var choice = await picker.PickSingleFileAsync();
                if (choice is not null) editor.Text = choice.Path;
            }
            catch (Exception ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try
            {
                var s = new Settings(editor.Text.Trim(), diff.Text.Trim(), merge.Text.Trim());
                if (s.Editor.Length > 0) ValidateEditor(s.Editor);
                GitRepository.ValidateToolName(s.DiffTool); GitRepository.ValidateToolName(s.MergeTool);
                Directory.CreateDirectory(ClientSettings.Folder);
                var tmp = SettingsFile + "." + Guid.NewGuid().ToString("N");
                try { File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(s)); File.Move(tmp, SettingsFile, true); }
                finally { File.Delete(tmp); }
            }
            catch (Exception ex) { e.Cancel = true; error.Text = ex.Message; error.Visibility = Visibility.Visible; }
        };
        await dialog.ShowAsync();
    }

    internal static Task DiffWorkingAsync(GitRepository repo, WorkingFile file, bool staged)
        => repo.ExternalWorkingDiffAsync(file, staged, Read().DiffTool);
    internal static Task DiffRevisionAsync(GitRepository repo, string revision, CommitFile file)
        => repo.ExternalRevisionDiffAsync(revision, file, Read().DiffTool);
    internal static Task DiffComparisonAsync(GitRepository repo, GitComparison comparison, CommitFile file)
        => repo.ExternalComparisonDiffAsync(comparison, file, Read().DiffTool);
    internal static Task MergeWorkingAsync(GitRepository repo, string path) => repo.ExternalMergeAsync(path, Read().MergeTool);
    internal static void OpenWorking(GitRepository repo, string path) => Launch(repo.WorkingEditorPath(path), repo.Root);

    internal static async Task OpenRevisionAsync(XamlRoot root, GitRepository repo, string revision, string path)
    {
        var cache = Path.Combine(Path.GetTempPath(), "FluentGit", "revision-files");
        var snapshot = await repo.MaterializeRevisionFileAsync(revision, path, cache);
        Launch(snapshot, Path.GetDirectoryName(snapshot)!);
    }

    private static void ValidateEditor(string exe)
    {
        if (!Path.IsPathFullyQualified(exe) || !Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe))
            throw new InvalidOperationException(L.Text("请选择已安装编辑器的 .exe 文件。"));
    }
    private static void Launch(string file, string directory)
    {
        var exe = Read().Editor;
        if (string.IsNullOrWhiteSpace(exe)) exe = DefaultEditor;
        ValidateEditor(exe);
        var start = new ProcessStartInfo(exe) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(file);
        using var process = Process.Start(start);
    }
}
