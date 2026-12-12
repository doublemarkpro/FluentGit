using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed class FirmwareDialog
{
    private readonly ContentDialog dialog;
    private readonly GitRepository repo;
    private readonly List<string> paths = [];
    private readonly ComboBox source = new() { Header = L.Text("源码提交"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox hash = new() { PlaceholderText = L.Text("完整提交哈希") };
    private readonly TextBox version = new() { Header = L.Text("版本标签"), PlaceholderText = "v1.0.0", MaxLength = 160 };
    private readonly TextBox target = new() { Header = L.Text("硬件型号（可选）"), PlaceholderText = "C2000", MaxLength = 160 };
    private readonly TextBox output = new() { PlaceholderText = L.Text("选择输出目录") };
    private readonly ContentControl input = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel files = new() { Spacing = 2, Margin = new(0, 0, 14, 0) };
    private readonly TextBlock feedback = Label("", 13, Muted);
    private readonly ProgressBar progress = new() { Visibility = Visibility.Collapsed };
    private FirmwarePackage? package;
    private bool busy;
    private int selection;
    private readonly CancellationTokenSource lifetime = new();

    internal FirmwareDialog(MainWindow window, XamlRoot root, GitRepository repo, RepositorySnapshot snapshot,
        IReadOnlyList<GitCommit> commits, FirmwareSource? head)
    {
        this.repo = repo;
        var form = new StackPanel { Spacing = 8, Margin = new(0, 0, 14, 0) };
        var fields = new StackPanel { Spacing = 9 };
        input.Content = fields;
        form.Children.Add(input);
        form.Children.Add(progress);
        feedback.TextWrapping = TextWrapping.Wrap;
        form.Children.Add(feedback);
        dialog = SyncDialog.Form(root, L.Text("固件发布"), form, L.Text("生成到本机"));
        dialog.RequestedTheme = (window.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;
        dialog.Resources["ContentDialogMaxWidth"] = 640d;
        form.Width = Math.Clamp(root.Size.Width - 115, 248, 528);
        dialog.SecondaryButtonText = L.Text("校验已有目录");
        dialog.CloseButtonText = L.Text("关闭");

        var note = Label(snapshot.Changes.Count > 0
            ? L.Text("工作区有未提交改动。请核对产物与选定提交是否一致。此操作不会编译、创建标签或上传。")
            : L.Text("打包已有编译产物，记录提交和校验值。只生成本地目录，不会创建标签或上传。"), 13, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        fields.Children.Add(note);
        var choices = new List<(string Text, string? Hash, string? Tag)>();
        if (head != null) choices.Add(($"HEAD  ·  {head.Commit[..9]}  {commits.FirstOrDefault(c => c.Hash == head.Commit)?.Subject}", head.Commit, null));
        choices.AddRange(snapshot.Tags.Select(t => (L.Text("标签") + "  ·  " + t, (string?)null, (string?)t)));
        choices.AddRange(commits.Where(c => c.Hash != head?.Commit).Select(c => ($"{c.ShortHash}  {c.Subject}", (string?)c.Hash, (string?)null)));
        choices.Add((L.Text("输入完整提交哈希…"), null, null));
        source.ItemsSource = choices.Select(c => c.Text).ToArray();
        fields.Children.Add(source);
        fields.Children.Add(hash);
        Name(hash, L.Text("完整提交哈希"));
        FirmwareSource? pinned = null;
        source.SelectionChanged += async (_, _) =>
        {
            int generation = ++selection;
            pinned = null;
            hash.Text = "";
            if (source.SelectedIndex < 0) return;
            var choice = choices[source.SelectedIndex];
            if (head != null && source.SelectedIndex == 0) pinned = head;
            hash.IsReadOnly = choice.Tag != null || choice.Hash != null;
            hash.Text = choice.Hash ?? "";
            feedback.Text = "";
            if (choice.Tag is not { } tag) return;
            version.Text = tag;
            try
            {
                var resolved = await repo.PinFirmwareSourceAsync("refs/tags/" + tag, lifetime.Token);
                if (generation != selection) return;
                pinned = resolved;
                hash.Text = resolved.Commit;
            }
            catch (Exception ex) { if (generation == selection) feedback.Text = ex.Message; }
        };
        hash.TextChanged += (_, _) => Validate();
        version.TextChanged += (_, _) => Validate();
        output.TextChanged += (_, _) => Validate();
        source.SelectedIndex = 0;
        var pair = new Grid { ColumnSpacing = 10 };
        pair.ColumnDefinitions.Add(StarCol()); pair.ColumnDefinitions.Add(StarCol());
        Place(pair, version); Place(pair, target, column: 1);
        fields.Children.Add(pair);
        fields.Children.Add(Button(L.Text("添加编译产物…"), "\uE710", async (_, _) => await RunAsync("", async token =>
        {
            var picker = new FileOpenPicker(window.AppWindow.Id) { SettingsIdentifier = "firmware-inputs" };
            picker.FileTypeFilter.Add("*");
            var selected = await picker.PickMultipleFilesAsync();
            token.ThrowIfCancellationRequested();
            if (selected == null) return;
            foreach (var item in selected)
                if (!paths.Contains(item.Path, StringComparer.OrdinalIgnoreCase)) paths.Add(item.Path);
            RenderFiles();
        })));
        fields.Children.Add(new ScrollViewer { Content = files, MaxHeight = 120 });
        RenderFiles();
        var folder = new Grid { ColumnSpacing = 6 };
        folder.ColumnDefinitions.Add(StarCol()); folder.ColumnDefinitions.Add(AutoCol());
        Name(output, L.Text("选择输出目录"));
        Place(folder, output);
        Place(folder, IconButton(L.Text("选择输出目录"), "\uE8B7", async (_, _) => await RunAsync("", async token =>
        {
            if (await window.PickFolderAsync() is { } dir && !token.IsCancellationRequested) output.Text = dir;
        })), column: 1);
        fields.Children.Add(folder);
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            string progressText = L.Text("正在复制产物并校验 SHA256…");
            var copying = new Progress<string>(name => { if (busy) feedback.Text = progressText + "  " + name; });
            await RunAsync(progressText, async token =>
                package = await repo.ExportFirmwareAsync(pinned ?? new FirmwareSource(hash.Text.Trim().ToLowerInvariant()), version.Text.Trim(),
                    target.Text.Trim(), paths, output.Text.Trim(), copying, token));
        };
        dialog.SecondaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            await RunAsync(L.Text("正在校验目录和源码版本…"), async token =>
            {
                if (await window.PickFolderAsync() is { } dir)
                    package = await repo.VerifyFirmwareAsync(dir, token);
            });
        };
        dialog.Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            lifetime.Cancel();
        };
        Validate();
    }

    internal async Task<FirmwarePackage?> OpenAsync()
    {
        try { await dialog.ShowAsync(); return package; }
        finally { selection++; lifetime.Cancel(); lifetime.Dispose(); }
    }

    private async Task RunAsync(string text, Func<CancellationToken, Task> action)
    {
        if (busy) return;
        busy = true;
        feedback.Text = text;
        input.IsEnabled = false;
        dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
        dialog.CloseButtonText = L.Text("取消");
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        try { await action(lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { feedback.Text = ex.Message; }
        finally
        {
            busy = false;
            input.IsEnabled = dialog.IsSecondaryButtonEnabled = true;
            dialog.CloseButtonText = L.Text("关闭");
            progress.IsIndeterminate = false;
            progress.Visibility = Visibility.Collapsed;
            Validate();
        }
        if (package != null || lifetime.IsCancellationRequested) dialog.Hide();
        else if (feedback.Text == text) feedback.Text = "";
    }

    private void Validate() => dialog.IsPrimaryButtonEnabled = !busy && paths.Count > 0 &&
        !string.IsNullOrWhiteSpace(version.Text) && !string.IsNullOrWhiteSpace(output.Text) && hash.Text.Trim().Length is 40 or 64;

    private void RenderFiles()
    {
        files.Children.Clear();
        if (paths.Count == 0) files.Children.Add(Label(L.Text("可多选 BIN、HEX、ELF、MAP 和发布说明等文件。"), 12, Muted));
        foreach (var path in paths)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(AutoCol());
            var caption = Label(Path.GetFileName(path), 13);
            ToolTipService.SetToolTip(caption, path);
            Place(row, caption);
            Place(row, IconButton(L.Text("移除") + " " + Path.GetFileName(path), "\uE711",
                (_, _) => { paths.Remove(path); RenderFiles(); Validate(); }), column: 1);
            files.Children.Add(row);
        }
    }
}
