using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FluentGit.Views;

internal static partial class CustomActionsDialog
{
    internal static async Task RunAsync(XamlRoot root, GitRepository repo, string? relativeFile = null, string? revision = null)
    {
        var available = CustomActionsCatalog.Read(repo.Root);
        if (repo.IsBare && relativeFile is null) available.RemoveAll(a => a.ForFile);
        if (available.Count == 0)
        {
            var empty = new ContentDialog { XamlRoot = root, Title = L.Text("自定义操作"), Content = L.Text("此仓库还没有可运行的操作。"),
                PrimaryButtonText = L.Text("管理操作"), CloseButtonText = L.Text("关闭") };
            if (await empty.ShowAsync() == ContentDialogResult.Primary) await ManageAsync(root, repo);
            return;
        }
        var snapshot = await repo.SnapshotAsync();
        var sha = snapshot.HasHead || revision is not null
            ? (await repo.HistoryAsync(revision ?? "HEAD", take: 1)).FirstOrDefault()?.Hash : null;
        var action = new ComboBox { Header = L.Text("操作"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = available.Select(Description).ToList() };
        var branches = snapshot.Branches.Select(b => b.Name).Prepend(snapshot.Branch).Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.Ordinal).ToList();
        var branch = new ComboBox { Header = L.Text("分支"), ItemsSource = branches, SelectedIndex = branches.Count > 0 ? 0 : -1 };
        var file = new TextBox { Header = L.Text("仓库文件"), Text = relativeFile ?? "" };
        var selectFile = new Button { Content = L.Text("选择仓库文件…") };
        var input = new TextBox { Header = L.Text("输入文本") };
        var external = new TextBox { Header = L.Text("文件参数") };
        var selectExternal = new Button { Content = L.Text("浏览文件参数…") };
        var preview = new TextBox { Header = L.Text("将执行的程序与参数"), AcceptsReturn = true, IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
            TextWrapping = TextWrapping.Wrap, MinHeight = 65, MaxHeight = 160 };
        var body = Panel(root);
        foreach (var control in new UIElement[] { action, file, selectFile, branch, input, external, selectExternal, preview }) body.Children.Add(control);
        var dialog = new ContentDialog { XamlRoot = root, Title = L.Text("运行自定义操作"), Content = Scroll(root, body),
            PrimaryButtonText = L.Text("运行"), CloseButtonText = L.Text("取消"), IsPrimaryButtonEnabled = false };
        var version = 0;
        Guid previous = Guid.Empty;
        CustomActionContext Context() => new(!available[action.SelectedIndex].ForFile || string.IsNullOrWhiteSpace(file.Text) ? null : file.Text,
            branch.SelectedItem as string, sha,
            input.Text, string.IsNullOrWhiteSpace(external.Text) ? null : external.Text);
        async Task PreviewAsync()
        {
            if (action.SelectedIndex < 0) return;
            var id = ++version;
            var selected = available[action.SelectedIndex];
            bool Uses(string key) => selected.Uses(key);
            static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
            if (previous != selected.Id)
            {
                previous = selected.Id;
                input.Header = selected.TextLabel ?? L.Text("输入文本"); input.Text = selected.TextDefault ?? "";
                external.Header = selected.PathLabel ?? L.Text("文件参数");
                external.Text = selected.PathDefault is { Length: > 0 } path ? Path.Combine(repo.Root, path) : "";
            }
            file.Visibility = selectFile.Visibility = Show(selected.ForFile);
            branch.Visibility = Show(Uses("${branch}"));
            input.Visibility = Show(Uses("${input}"));
            external.Visibility = selectExternal.Visibility = Show(Uses("${pick:file}"));
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var result = await repo.PrepareCustomActionAsync(selected, Context());
                if (id != version) return;
                preview.Text = $"{result.Directory}\n{result.Executable}\n" + string.Join("\n", result.Arguments.Select(a => "  " + a));
                if (result.ScriptVariables is { Count: > 0 } env)
                    preview.Text += "\n\n" + string.Join("\n", env.Select(pair => pair.Key + "=" + pair.Value));
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex) { if (id == version) preview.Text = ex.Message; }
        }
        async Task PickAsync(TextBox field, bool local)
        {
            try
            {
                string? picked;
                if (!local && available[action.SelectedIndex].SavePath)
                {
                    var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(root.ContentIslandEnvironment.AppWindowId)
                        { SuggestedFileName = Path.GetFileName(field.Text) };
                    picked = (await picker.PickSaveFileAsync())?.Path;
                }
                else picked = await PickFileAsync(root, "*");
                if (picked is null) return;
                field.Text = local ? Path.GetRelativePath(repo.Root, picked) : picked;
            }
            catch (Exception ex) { preview.Text = ex.Message; }
        }
        selectFile.Click += async (_, _) => await PickAsync(file, true);
        selectExternal.Click += async (_, _) => await PickAsync(external, false);
        action.SelectionChanged += async (_, _) => await PreviewAsync();
        branch.SelectionChanged += async (_, _) => await PreviewAsync();
        foreach (var field in new[] { file, external, input }) field.TextChanged += async (_, _) => await PreviewAsync();
        action.SelectedIndex = relativeFile == null ? 0 : Math.Max(0, available.FindIndex(a => a.ForFile));
        await PreviewAsync();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ShowResultAsync(root, repo, available[action.SelectedIndex], Context());
    }

    private static async Task ShowResultAsync(XamlRoot root, GitRepository repo, CustomActionDefinition action, CustomActionContext context)
    {
        using var cancel = new CancellationTokenSource();
        var state = new TextBlock { Text = L.Text("正在运行…"), TextWrapping = TextWrapping.Wrap };
        var stdout = OutputBox(L.Text("标准输出"));
        var stderr = OutputBox(L.Text("标准错误"));
        var body = Panel(root); body.Children.Add(state); body.Children.Add(stdout); body.Children.Add(stderr);
        var result = new ContentDialog { XamlRoot = root, Title = action.Name, CloseButtonText = L.Text("停止"), Content = Scroll(root, body) };
        var done = false;
        result.Closing += (_, e) =>
        {
            if (done) return;
            e.Cancel = true;
            state.Text = L.Text("正在停止…");
            cancel.Cancel();
        };
        result.Opened += async (_, _) =>
        {
            try
            {
                var outcome = await repo.RunCustomActionAsync(action, context, cancel.Token);
                state.Text = L.Format($"退出码 {outcome.ExitCode}");
                stdout.Text = outcome.Output;
                stderr.Text = outcome.Error;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { state.Text = L.Text("操作已停止"); }
            catch (Exception ex) { state.Text = L.Text("操作失败"); stderr.Text = ex.Message; }
            finally { done = true; result.CloseButtonText = L.Text("关闭"); }
        };
        await result.ShowAsync();
    }

    private static TextBox OutputBox(string label) => new() { Header = label, AcceptsReturn = true, IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap, MinHeight = 56, MaxHeight = 170, FontFamily = new FontFamily("Consolas") };
}
