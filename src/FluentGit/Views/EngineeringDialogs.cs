using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed partial class EngineeringDialogs
{
    private readonly MainWindow window;
    private readonly XamlRoot root;
    private readonly StackPanel body = new() { Spacing = 9, Margin = new(0, 0, 16, 0) };
    private readonly EngineeringCatalog catalog = new(ClientSettings.Folder);
    private readonly StackPanel fields = new() { Spacing = 9 };
    private readonly ContentControl editor = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressBar progress = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock message = Wrapped("", 13);
    private readonly ContentDialog dialog;
    private CancellationTokenSource? running;
    private bool closed;
    private readonly Button openFolder = new() { Content = L.Text("打开目录"), Visibility = Visibility.Collapsed };
    private string? resultDirectory;

    internal EngineeringDialogs(MainWindow window, XamlRoot root, ElementTheme theme)
    {
        this.window = window;
        this.root = root;
        editor.Content = fields;
        body.Children.Add(editor);
        body.Children.Add(progress);
        message.IsTextSelectionEnabled = true;
        body.Children.Add(message);
        body.Children.Add(openFolder);
        openFolder.Click += async (_, _) =>
        {
            if (resultDirectory is string dir)
                await RunAsync("", async _ => await LaunchAsync(dir));
        };
        dialog = SyncDialog.Form(root, "", body, "");
        dialog.RequestedTheme = theme;
        body.Width = Math.Clamp(root.Size.Width - 135, 290, 590);
        dialog.Resources["ContentDialogMaxWidth"] = 680d;
        dialog.CloseButtonText = L.Text("关闭");
        dialog.Closing += (_, e) =>
        {
            if (running != null) { e.Cancel = true; running.Cancel(); }
            else closed = true;
        };
    }

    private static TextBlock Wrapped(string text, double size = 13, string color = Muted)
    {
        var line = Label(text, size, color);
        line.TextWrapping = TextWrapping.Wrap;
        line.TextTrimming = TextTrimming.None;
        return line;
    }

    private void ShowResult(string status, string? directory = null)
    {
        message.Text = status;
        resultDirectory = directory;
        openFolder.Visibility = directory == null ? Visibility.Collapsed : Visibility.Visible;
        if (status.Length > 0)
            message.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!message.IsLoaded || closed) return;
                message.UpdateLayout();
                message.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1 });
            });
    }

    private async Task RunAsync(string status, Func<CancellationToken, Task> action)
    {
        if (running != null || closed) return;
        using var request = new CancellationTokenSource();
        running = request;
        bool enabled = dialog.IsPrimaryButtonEnabled;
        editor.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
        openFolder.IsEnabled = false;
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        dialog.CloseButtonText = L.Text("取消");
        if (status.Length > 0) ShowResult(status);
        try { await action(request.Token); }
        catch (OperationCanceledException) { ShowResult(L.Text("已取消")); }
        catch (Exception e) { ShowResult(e.Message); }
        finally
        {
            running = null;
            editor.IsEnabled = openFolder.IsEnabled = true;
            dialog.IsPrimaryButtonEnabled = enabled;
            progress.IsIndeterminate = false;
            progress.Visibility = Visibility.Collapsed;
            dialog.CloseButtonText = L.Text("关闭");
        }
    }

    private Grid Pick(TextBox input, string label, Func<Task<string?>> pick)
    {
        var grid = new Grid { ColumnSpacing = 7 };
        grid.ColumnDefinitions.Add(StarCol()); grid.ColumnDefinitions.Add(AutoCol());
        Name(input, label);
        input.PlaceholderText = label;
        Place(grid, input);
        var button = IconButton(label, "\uE8B7", async (_, _) =>
        {
            try { if (await pick() is string path && !closed) input.Text = path; }
            catch (Exception ex) { ShowResult(ex.Message); }
        });
        button.VerticalAlignment = VerticalAlignment.Bottom;
        Place(grid, button, column: 1);
        return grid;
    }

    private async Task<string?> PickFileAsync(string kind, string filter = "*")
    {
        var picker = new FileOpenPicker(window.AppWindow.Id) { SettingsIdentifier = kind };
        picker.FileTypeFilter.Add(filter);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private static async Task LaunchAsync(string path) =>
        await Launcher.LaunchFolderAsync(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(path));

    private static string[] LinesOf(TextBox box) =>
        box.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static TextBox LinesBox(string header, string hint, string value = "") => new()
    {
        Header = header, PlaceholderText = hint, Text = value, AcceptsReturn = true,
        MinHeight = 78, MaxHeight = 168, TextWrapping = TextWrapping.NoWrap
    };

    internal async Task SourceAsync(GitRepository repo)
    {
        var snapshot = await repo.SnapshotAsync();
        var head = snapshot.HasHead ? await repo.PinFirmwareSourceAsync("HEAD") : null;
        var choices = new List<(string Text, string? Hash, string? Tag)>();
        if (head != null) choices.Add(("HEAD  ·  " + head.Commit[..9], head.Commit, null));
        choices.AddRange(snapshot.Tags.Select(tag => (L.Text("标签") + "  ·  " + tag, (string?)null, (string?)tag)));
        var commits = await repo.HistoryAsync(take: 100, includeStashes: false);
        choices.AddRange(commits.Where(c => c.Hash != head?.Commit).Select(c => (c.ShortHash + "  " + c.Subject, (string?)c.Hash, (string?)null)));
        choices.Add((L.Text("输入完整提交哈希…"), null, null));
        var source = new ComboBox
        {
            Header = L.Text("源码提交"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices.Select(c => c.Text).ToArray(), SelectedIndex = 0
        };
        var manual = new TextBox { PlaceholderText = L.Text("完整提交哈希") };
        Name(manual, manual.PlaceholderText);
        var exclusions = LinesBox(L.Text("排除路径（可选，每行一项）"), "build\r\n**/*.map");
        var output = new TextBox();
        void Select() => manual.Visibility = source.SelectedIndex == choices.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
        source.SelectionChanged += (_, _) => Select();
        Select();
        fields.Children.Add(Wrapped(L.Text("仅归档选定提交中的文件。遵循 Git 归档属性，不包含未保存的改动或子模块内容。")));
        fields.Children.Add(source); fields.Children.Add(manual);
        fields.Children.Add(exclusions);
        fields.Children.Add(Pick(output, L.Text("选择输出目录"), window.PickFolderAsync));
        dialog.Title = L.Text("源码归档");
        dialog.PrimaryButtonText = L.Text("导出 ZIP");
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await RunAsync(L.Text("正在生成源码包…"), async token =>
            {
                var selected = choices[source.SelectedIndex];
                var pinned = head != null && source.SelectedIndex == 0 ? head :
                    selected.Tag != null ? await repo.PinFirmwareSourceAsync("refs/tags/" + selected.Tag, token)
                    : new FirmwareSource(selected.Hash ?? manual.Text.Trim().ToLowerInvariant());
                var archive = await repo.ExportSourceZipAsync(pinned, output.Text.Trim(), LinesOf(exclusions), token);
                ShowResult(L.Format($"已归档 {archive.FileCount} 个文件") + "\n" + archive.FilePath +
                    "\n" + archive.Commit + "\nSHA256  " + archive.Sha256, Path.GetDirectoryName(archive.FilePath));
            });
        };
        await dialog.ShowAsync();
    }
}
