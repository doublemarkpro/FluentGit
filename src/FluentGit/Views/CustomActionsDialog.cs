using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace FluentGit.Views;

internal static partial class CustomActionsDialog
{
    internal static async Task ManageAsync(XamlRoot root, GitRepository? repo)
    {
        while (true)
        {
            var actions = CustomActionsCatalog.Read(repo?.Root);
            var rows = new ListView { ItemsSource = actions.Select(Description).ToList(), MaxHeight = 320, MinHeight = 70,
                SelectedIndex = actions.Count > 0 ? 0 : -1 };
            var body = Panel(root);
            if (actions.Count == 0) body.Children.Add(new TextBlock { Text = L.Text("尚未配置自定义操作。") });
            else body.Children.Add(rows);
            var dialog = new ContentDialog { XamlRoot = root, Title = L.Text("管理自定义操作"), Content = body,
                PrimaryButtonText = L.Text("编辑"), SecondaryButtonText = L.Text("添加"), CloseButtonText = L.Text("关闭"), IsPrimaryButtonEnabled = actions.Count > 0 };
            Func<Task>? follow = null;
            var transfers = new MenuFlyout();
            var tools = new DropDownButton { Content = L.Text("导入、导出与排序"), Flyout = transfers };
            body.Children.Add(tools);
            Command(L.Text("从 JSON 文件导入…"), () => ImportAsync(root, repo, false));
            Command(L.Text("导出到 JSON 文件…"), () => ExportAsync(root, repo, actions, false), actions.Count > 0);
            if (repo is { IsBare: false })
            {
                transfers.Items.Add(new MenuFlyoutSeparator());
                Command(L.Text("导入此仓库的共享操作…"), () => ImportAsync(root, repo, true));
                Command(L.Text("保存共享操作到此仓库…"), () => ExportAsync(root, repo, actions, true), actions.Count > 0);
            }
            if (actions.Count > 1)
            {
                transfers.Items.Add(new MenuFlyoutSeparator());
                Command(L.Text("上移所选操作"), () => Move(-1));
                Command(L.Text("下移所选操作"), () => Move(1));
            }
            var choice = await dialog.ShowAsync();
            if (follow is not null)
            {
                try { await follow(); }
                catch (Exception ex) { await new ContentDialog { XamlRoot = root, Title = L.Text("操作未完成"), Content = ex.Message, CloseButtonText = L.Text("关闭") }.ShowAsync(); }
                continue;
            }
            if (choice == ContentDialogResult.None) return;
            var edit = choice == ContentDialogResult.Primary ? actions[rows.SelectedIndex] : null;
            await EditAsync(root, repo, edit);

            void Command(string title, Func<Task> task, bool enabled = true)
            {
                var item = new MenuFlyoutItem { Text = title, IsEnabled = enabled };
                item.Click += (_, _) => { follow = task; dialog.Hide(); };
                transfers.Items.Add(item);
            }
            Task Move(int direction)
            {
                var i = rows.SelectedIndex;
                if (i >= 0 && i + direction >= 0 && i + direction < actions.Count) CustomActionsCatalog.Move(actions[i].Id, actions[i + direction].Id);
                return Task.CompletedTask;
            }
        }
    }

    private static string Description(CustomActionDefinition a) =>
        $"{a.Name} · {(a.ForFile ? L.Text("文件") : L.Text("仓库"))} · {(a.RepositoryRoot is null ? L.Text("所有仓库") : L.Text("当前仓库"))}";

    private static async Task EditAsync(XamlRoot root, GitRepository? repo, CustomActionDefinition? existing)
    {
        var name = new TextBox { Header = L.Text("名称"), Text = existing?.Name ?? "", PlaceholderText = L.Text("例如：列出工作区更改") };
        var kind = new ComboBox { Header = L.Text("执行方式"), ItemsSource = new[] { "Git", L.Text("外部程序"), L.Text("Bash 脚本文件"), L.Text("Bash 命令") }, SelectedIndex = (int)(existing?.Kind ?? CustomActionKind.Git) };
        var program = new TextBox { Header = L.Text("程序或脚本路径"), Text = existing?.Program ?? "" };
        var browse = new Button { Content = L.Text("选择文件…") };
        var target = new ComboBox { Header = L.Text("运行上下文"), ItemsSource = new[] { L.Text("仓库"), L.Text("所选文件") }, SelectedIndex = existing?.ForFile == true ? 1 : 0 };
        var local = new CheckBox { Content = L.Text("仅在当前仓库显示"), IsEnabled = repo != null, IsChecked = existing?.RepositoryRoot != null };
        var args = new TextBox { Header = L.Text("参数（每行一个，无需加引号）"), Text = string.Join("\n", existing?.Arguments ?? []),
            PlaceholderText = "status\n--short", AcceptsReturn = true, MinHeight = 68, MaxHeight = 120, FontFamily = new FontFamily("Consolas") };
        var helper = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.Text("可用变量：${repo:path}、${repo:name}、${file:relative}、${file:path}、${branch}、${sha}。用 ${input} 请求文本，用 ${pick:file} 打开文件选择器。") };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var body = Panel(root);
        foreach (var child in new UIElement[] { name, kind, program, browse, target, local, args, helper, error }) body.Children.Add(child);
        void SetProgram()
        {
            program.Visibility = kind.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
            browse.Visibility = kind.SelectedIndex is 1 or 2 ? Visibility.Visible : Visibility.Collapsed;
            program.Header = kind.SelectedIndex == 3 ? L.Text("Bash 命令") : L.Text("程序或脚本路径");
            program.AcceptsReturn = kind.SelectedIndex == 3;
            program.MaxHeight = 140;
        }
        SetProgram(); kind.SelectionChanged += (_, _) => SetProgram();
        browse.Click += async (_, _) =>
        {
            try { if (await PickFileAsync(root, kind.SelectedIndex == 2 ? ".sh" : ".exe") is { } selected) program.Text = selected; }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        var dialog = new ContentDialog { XamlRoot = root, Title = existing == null ? L.Text("新增自定义操作") : L.Text("编辑自定义操作"),
            Content = Scroll(root, body), PrimaryButtonText = L.Text("保存"), SecondaryButtonText = existing != null ? L.Text("删除…") : "", CloseButtonText = L.Text("取消") };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try
            {
                var lines = args.Text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
                string[] values = args.Text.Length == 0 ? [] : lines;
                var needsFile = values.Any(s => s.Contains("${file:path}") || s.Contains("${file:relative}"));
                var definition = (existing ?? new CustomActionDefinition(Guid.NewGuid(), "", CustomActionKind.Git, "", [], false, null)) with
                {
                    Name = name.Text.Trim(), Kind = (CustomActionKind)kind.SelectedIndex, Program = kind.SelectedIndex == 0 ? "" : program.Text.Trim(),
                    Arguments = values, ForFile = target.SelectedIndex == 1 || needsFile, RepositoryRoot = local.IsChecked == true ? repo?.Root : null
                };
                CustomActionsCatalog.Update(definition, false);
            }
            catch (Exception ex) { error.Text = ex.Message; e.Cancel = true; }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary && existing is not null)
        {
            var confirm = new ContentDialog { XamlRoot = root, Title = L.Text("删除自定义操作？"), Content = existing.Name,
                PrimaryButtonText = L.Text("删除"), CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() == ContentDialogResult.Primary) CustomActionsCatalog.Update(existing, true);
        }
    }

    private static StackPanel Panel(XamlRoot root) => new() { Spacing = 8, MinWidth = Math.Clamp(root.Size.Width * .55, 200, 420) };
    private static ScrollViewer Scroll(XamlRoot root, UIElement content) => new() { Content = content,
        MaxHeight = Math.Clamp(root.Size.Height - 230, 130, 550), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private static async Task<string?> PickFileAsync(XamlRoot root, string extension)
    {
        var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId);
        picker.FileTypeFilter.Add(extension);
        return (await picker.PickSingleFileAsync())?.Path;
    }
}
