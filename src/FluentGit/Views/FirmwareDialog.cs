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
    private readonly CheckBox includeNotes = new() { Content = L.Text("生成发布说明") };
    private FirmwareReleaseNotes? notes;
    private FirmwarePackage? package;
    internal string CatalogStatus { get; private set; } = "";
    private bool busy;
    private int selection;
    private readonly CancellationTokenSource lifetime = new();

    internal FirmwareDialog(MainWindow window, XamlRoot root, GitRepository repo, RepositorySnapshot snapshot,
        IReadOnlyList<GitCommit> commits, FirmwareSource? head, GitCommit? selected = null)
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
        if (selected != null && !choices.Any(c => c.Hash == selected.Hash))
            choices.Add(($"{selected.ShortHash}  ·  {selected.Subject}", selected.Hash, null));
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
        version.TextChanged += (_, _) => { feedback.Text = ""; Validate(); };
        output.TextChanged += (_, _) => { feedback.Text = ""; Validate(); };
        source.SelectedIndex = selected == null ? 0 : choices.FindIndex(c => c.Hash == selected.Hash);
        source.IsEnabled = selected == null;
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
        FirmwareSource CurrentSource() => pinned ?? new FirmwareSource(hash.Text.Trim().ToLowerInvariant());
        var releaseOptions = new Grid { ColumnSpacing = 8 };
        releaseOptions.ColumnDefinitions.Add(StarCol()); releaseOptions.ColumnDefinitions.Add(AutoCol());
        Place(releaseOptions, includeNotes);
        Place(releaseOptions, Button(L.Text("发布前检查"), "\uE73E", async (_, _) =>
            await RunAsync(L.Text("正在检查源码和产物…"), async token =>
            {
                var result = await repo.CheckEngineeringReleaseAsync(CurrentSource(), version.Text.Trim(), paths,
                    output.Text.Trim(), includeNotes.IsChecked == true, token);
                feedback.Text = string.Join("\n", new[]
                {
                    L.Format($"检查结果 · {paths.Count} 个文件 · {result.Bytes:N0} B"),
                    result.TagExists ? L.Text("本地标签与源码提交一致。") : L.Text("本地没有此标签，生成目录不会创建标签。"),
                    result.MatchesHead ? L.Text("所选提交与 HEAD 一致。") : L.Text("所选提交与 HEAD 不同，请核对产物来源。"),
                    result.LocalChanges == 0 ? L.Text("工作区干净。") : L.Format($"工作区有 {result.LocalChanges} 项未提交改动，请核对产物来源。"),
                    includeNotes.IsChecked == true && notes == null ? L.Text("仍需预览发布说明。") : ""
                }).TrimEnd();
                Reveal(feedback);
            })), column: 1);
        fields.Children.Add(releaseOptions);
        fields.Children.Add(NotesEditor(choices.Skip(head == null ? 0 : 1).ToArray(), CurrentSource));
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            string progressText = L.Text("正在复制产物并校验 SHA256…");
            var copying = new Progress<string>(name => { if (busy) feedback.Text = progressText + "  " + name; });
            await RunAsync(progressText, async token =>
                package = await repo.ExportFirmwareAsync(CurrentSource(), version.Text.Trim(), target.Text.Trim(),
                    paths, output.Text.Trim(), notes, copying, token));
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
        try
        {
            await action(lifetime.Token);
            if (package != null)
            {
                feedback.Text = L.Text("正在校验目录和源码版本…");
                try
                {
                    await new EngineeringCatalog(ClientSettings.Folder).ImportAsync(repo, package.DirectoryPath, lifetime.Token);
                    CatalogStatus = L.Text("已加入本机固件版本库，可按文件 SHA256 反查。");
                }
                catch (OperationCanceledException) { CatalogStatus = L.Text("未能加入固件版本库。") + " " + L.Text("已取消"); }
                catch (Exception ex) { CatalogStatus = L.Text("未能加入固件版本库。") + " " + ex.Message; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            feedback.Text = ex.Message;
            Reveal(feedback);
        }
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

    private static void Reveal(FrameworkElement element)
    {
        element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!element.IsLoaded || element.Visibility != Visibility.Visible) return;
            element.UpdateLayout();
            element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1 });
        });
    }

    private void Validate() => dialog.IsPrimaryButtonEnabled = !busy && paths.Count > 0 &&
        (includeNotes.IsChecked != true || notes != null) &&
        !string.IsNullOrWhiteSpace(version.Text) && !string.IsNullOrWhiteSpace(output.Text) && hash.Text.Trim().Length is 40 or 64;

    private StackPanel NotesEditor((string Text, string? Hash, string? Tag)[] choices, Func<FirmwareSource> currentSource)
    {
        var panel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var hint = Label(L.Text("RELEASE_NOTES.md 将包含作者、提交说明和文件路径。请先预览再生成。"), 12, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(hint);
        var baseline = new ComboBox
        {
            PlaceholderText = L.Text("选择起始标签或提交"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices.Select(c => c.Text).ToArray(), MinWidth = 0
        };
        Name(baseline, L.Text("起始版本（不含）"));
        var manual = new TextBox { PlaceholderText = L.Text("起始版本的完整哈希"), Visibility = Visibility.Collapsed };
        Name(manual, manual.PlaceholderText);
        var content = Label("", 12);
        content.TextWrapping = TextWrapping.Wrap;
        content.TextTrimming = TextTrimming.None;
        content.IsTextSelectionEnabled = true;
        content.Margin = new(0, 0, 14, 0);
        var preview = new ScrollViewer { Content = content, MaxHeight = 170, Visibility = Visibility.Collapsed };
        var show = Button(L.Text("预览说明"), "\uE8A5", async (_, _) =>
            await RunAsync(L.Text("正在整理发布说明…"), async token =>
            {
                notes = null;
                preview.Visibility = Visibility.Collapsed;
                var item = choices[baseline.SelectedIndex];
                var start = item.Tag is string tag
                    ? await repo.PinFirmwareSourceAsync("refs/tags/" + tag, token)
                    : new FirmwareSource(item.Hash ?? manual.Text.Trim().ToLowerInvariant());
                var result = await repo.PreviewFirmwareNotesAsync(start, currentSource(), token);
                token.ThrowIfCancellationRequested();
                const int limit = 16000;
                var markdown = result.Markdown;
                if (markdown.Length > limit)
                {
                    int stop = markdown.LastIndexOf('\n', limit);
                    markdown = markdown[..(stop + 1)] + L.Text("预览已截断，生成的文件将包含全部记录。");
                }
                content.Text = markdown;
                preview.Visibility = Visibility.Visible;
                preview.ChangeView(null, 0, null, true);
                notes = result;
                Reveal(preview);
            }));
        var controls = new Grid { ColumnSpacing = 6 };
        controls.ColumnDefinitions.Add(StarCol()); controls.ColumnDefinitions.Add(AutoCol());
        Place(controls, baseline);
        Place(controls, show, column: 1);
        panel.Children.Add(controls);
        panel.Children.Add(manual);
        panel.Children.Add(preview);

        void ResetPreview()
        {
            feedback.Text = "";
            notes = null;
            preview.Visibility = Visibility.Collapsed;
            panel.Visibility = includeNotes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            bool entering = baseline.SelectedIndex == choices.Length - 1;
            manual.Visibility = entering ? Visibility.Visible : Visibility.Collapsed;
            show.IsEnabled = hash.Text.Trim().Length is 40 or 64 && baseline.SelectedIndex >= 0 &&
                (!entering || manual.Text.Trim().Length is 40 or 64);
            Validate();
        }
        includeNotes.Checked += (_, _) => { ResetPreview(); Reveal(panel); };
        includeNotes.Unchecked += (_, _) => ResetPreview();
        manual.TextChanged += (_, _) => ResetPreview();
        hash.TextChanged += (_, _) => ResetPreview();
        source.SelectionChanged += (_, _) => ResetPreview();
        baseline.SelectionChanged += (_, _) => ResetPreview();
        ResetPreview();
        return panel;
    }

    private void RenderFiles()
    {
        feedback.Text = "";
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
