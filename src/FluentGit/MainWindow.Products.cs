using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private ContentDialog ProductDialog(string title, FrameworkElement content, string action = "")
    {
        content.Width = Math.Clamp(frame.XamlRoot.Size.Width - 138, 320, 750);
        var dialog = new ContentDialog
        {
            Title = title, XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme,
            Content = content, CloseButtonText = action.Length == 0 ? L.Text("关闭") : L.Text("取消"),
            PrimaryButtonText = action, DefaultButton = ContentDialogButton.Close
        };
        dialog.Resources["ContentDialogMaxWidth"] = 838d;
        return dialog;
    }

    private static TextBlock ProductHint(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brush(Muted), IsTextSelectionEnabled = true
    };

    private async Task<bool> ProductWorkAsync(string title, Func<CancellationToken, Task> work)
    {
        using var source = new CancellationTokenSource();
        var dialog = ProductDialog(title, new ProgressBar { IsIndeterminate = true });
        dialog.CloseButtonText = L.Text("取消");
        Exception? failure = null;
        bool finished = false, success = false;
        dialog.Closing += (_, args) =>
        {
            if (finished) return;
            args.Cancel = true;
            source.Cancel();
        };
        dialog.Opened += async (_, _) =>
        {
            try
            {
                await work(source.Token);
                success = true;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception error) { failure = error; }
            finally { finished = true; dialog.Hide(); }
        };
        await dialog.ShowAsync();
        if (failure != null) throw failure;
        return success;
    }

    private static FrameworkElement PartsTree(IReadOnlyList<ProductPart> parts)
    {
        var tree = new StackPanel { Spacing = 4, Padding = new(10, 10, 20, 10) };
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var role = i == 0 ? L.Text("主工程") : part.Parent == null ? L.Text("公共库") : L.Text("子模块");
            var row = H.Grid(H.Auto, H.Auto, H.Star(), H.Auto);
            row.ColumnSpacing = 9;
            row.Margin = new(part.Parent != null ? 34 : i == 0 ? 0 : 14, 1, 0, 1);
            Place(row, Icon(part.Parent != null ? "\uE8B7" : i == 0 ? "\uE80F" : "\uE8F1", 15, Green));
            Place(row, Label(role, 12, Muted), column: 1);
            var name = Label(part.Folder, 14, Ink, i == 0);
            ToolTipService.SetToolTip(name, part.Root);
            Place(row, name, column: 2);
            var value = part.Branch + "   " + (part.Commit.Length == 0 ? "" : part.Commit[..9]);
            if (part.LocalChanges != 0) value += "   ·   " + L.Format($"{part.LocalChanges} 项本机改动");
            Place(row, Label(value, 12, Muted), column: 3);
            tree.Children.Add(row);
        }
        return H.Card(new ScrollViewer { MaxHeight = 185, Content = tree });
    }

    private async Task ProductsAsync()
    {
        var catalog = new ProductCatalog(ClientSettings.Folder);
        Guid selected = default;
        while (true)
        {
            var products = await catalog.ListAsync();
            if (products.Length == 0)
            {
                if (await EditProductAsync(catalog, null) is not { } first) return;
                selected = first.Id;
                continue;
            }
            var panel = new StackPanel { Spacing = 12 };
            var dialog = ProductDialog(L.Text("产品工程"), panel);
            var top = H.Grid(H.Star(), H.Auto, H.Auto);
            top.ColumnSpacing = 8;
            var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = products.Select(p => p.Name).ToArray() };
            Name(picker, L.Text("产品工程"));
            Place(top, picker);
            panel.Children.Add(top);
            var content = new Border();
            panel.Children.Add(content);
            Func<Task>? next = null;
            Button Action(string title, string icon, Func<Task> run, bool accent = false)
                => Button(title, icon, (_, _) => { next = run; dialog.Hide(); }, accent);
            Place(top, Action(L.Text("新建产品"), "\uE710", async () =>
            {
                if (await EditProductAsync(catalog, null) is { } added) selected = added.Id;
            }), column: 1);
            Place(top, Action(L.Text("编辑仓库"), "\uE70F", async () =>
                await EditProductAsync(catalog, products[picker.SelectedIndex])), column: 2);
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedIndex < 0) return;
                var product = products[picker.SelectedIndex];
                selected = product.Id;
                var body = new StackPanel { Spacing = 10 };
                content.Child = body;
                body.Children.Add(Label(L.Text("当前仓库"), 14, Ink, true));
                body.Children.Add(PartsTree(product.Roots.Select(root =>
                    new ProductPart(root, Path.GetFileName(root), null, "", "", 0)).ToArray()));
                var commands = Row();
                commands.Children.Add(Action(L.Text("记录产品版本"), "\uE74E", () => RecordProductAsync(catalog, product), true));
                commands.Children.Add(Action(L.Text("批量更新"), "\uE895", () => ProductUpdateAsync(product.Name, product.Roots)));
                commands.Children.Add(Action(L.Text("统一打标签"), "\uE8EC", () => ProductTagAsync(product.Name, product.Roots)));
                body.Children.Add(commands);
                var baselines = product.Baselines;
                if (baselines.Length == 0)
                {
                    body.Children.Add(ProductHint(L.Text("记录第一个版本后，可以对比各仓库改动、导出交付记录或恢复到新目录。")));
                    return;
                }
                var selectors = H.Grid(H.Star(), H.Star());
                selectors.ColumnSpacing = 10;
                var versions = baselines.Select(b => b.Name + "  ·  " + b.Created.LocalDateTime.ToString("yyyy-MM-dd HH:mm")).ToArray();
                var from = new ComboBox { Header = L.Text("对比起点"), HorizontalAlignment = HorizontalAlignment.Stretch,
                    ItemsSource = new[] { L.Text("从最初提交开始") }.Concat(versions).ToArray(), SelectedIndex = baselines.Length > 1 ? 2 : 0 };
                var to = new ComboBox { Header = L.Text("目标版本"), HorizontalAlignment = HorizontalAlignment.Stretch,
                    ItemsSource = versions };
                Place(selectors, from);
                Place(selectors, to, column: 1);
                body.Children.Add(selectors);
                var graph = new Border();
                var delivery = ProductHint("");
                body.Children.Add(graph);
                body.Children.Add(delivery);
                var actions = Row();
                var compare = Action(L.Text("对比与交付报告"), "\uE9D9", () => CompareProductAsync(catalog, product.Name,
                    from.SelectedIndex <= 0 ? null : baselines[from.SelectedIndex - 1], baselines[to.SelectedIndex]));
                actions.Children.Add(compare);
                actions.Children.Add(Action(L.Text("恢复到新目录"), "\uE8B7", () => RestoreProductAsync(catalog, baselines[to.SelectedIndex])));
                body.Children.Add(actions);
                from.SelectionChanged += (_, _) => compare.IsEnabled = from.SelectedIndex != to.SelectedIndex + 1;
                to.SelectionChanged += (_, _) =>
                {
                    if (to.SelectedIndex < 0) return;
                    var version = baselines[to.SelectedIndex];
                    graph.Child = PartsTree(version.Parts);
                    delivery.Text = version.Delivery;
                    delivery.Visibility = delivery.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                    compare.IsEnabled = from.SelectedIndex != to.SelectedIndex + 1;
                };
                to.SelectedIndex = 0;
            };
            picker.SelectedIndex = Math.Max(0, Array.FindIndex(products, p => p.Id == selected));
            await dialog.ShowAsync();
            if (next == null) return;
            await RunAsync(L.Text("产品工程"), next, true);
        }
    }

    private async Task<ProductDefinition?> EditProductAsync(ProductCatalog catalog, ProductDefinition? product)
    {
        var body = new StackPanel { Spacing = 10 };
        var name = new TextBox { Header = L.Text("产品名称"), Text = product?.Name ?? "", MaxLength = 120 };
        body.Children.Add(name);
        body.Children.Add(ProductHint(L.Text("首个勾选的仓库是主工程，其余作为公共库。子模块会随上级仓库自动记录。")));
        var rows = new StackPanel { Spacing = 4, Padding = new(0, 0, 16, 0) };
        body.Children.Add(new ScrollViewer { Content = rows, MaxHeight = Math.Clamp(frame.XamlRoot.Size.Height - 420, 125, 310) });
        var dialog = ProductDialog(L.Text("产品工程"), body, L.Text("保存"));
        var roots = (product?.Roots ?? []).Concat(sessions.Select(p => p.Repository.Root)).Concat(recent.Paths)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var chosen = new HashSet<string>(product?.Roots ?? [], StringComparer.OrdinalIgnoreCase);
        if (product == null && current != null) chosen.Add(current.Repository.Root);
        void Update() => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text) && chosen.Count > 0;
        void Draw()
        {
            rows.Children.Clear();
            foreach (var path in roots)
            {
                var row = H.Grid(H.Star(), H.Auto);
                var check = new CheckBox { Content = path, IsChecked = chosen.Contains(path),
                    HorizontalAlignment = HorizontalAlignment.Stretch };
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) chosen.Add(path); else chosen.Remove(path);
                    Update();
                };
                Place(row, check);
                Place(row, IconButton(L.Text("设为主工程"), "\uE74A", (_, _) =>
                {
                    roots.Remove(path);
                    roots.Insert(0, path);
                    chosen.Add(path);
                    Draw();
                }), column: 1);
                rows.Children.Add(row);
            }
            Update();
        }
        name.TextChanging += (_, _) => Update();
        body.Children.Add(Button(L.Text("添加仓库"), "\uE710", async (_, _) =>
        {
            try
            {
                if (await PickFolderAsync() is not string root) return;
                if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase)) roots.Add(root);
                chosen.Add(root);
                Draw();
            }
            catch (Exception error) { body.Children.Add(ProductHint(error.Message)); }
        }));
        Draw();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return await catalog.SaveAsync(product, name.Text, roots.Where(chosen.Contains));
    }

    private async Task RecordProductAsync(ProductCatalog catalog, ProductDefinition product)
    {
        var parts = await catalog.InspectAsync(product);
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(PartsTree(parts));
        body.Children.Add(ProductHint(L.Text("将已提交的历史归档到本机，首次记录可能占用较多磁盘空间。未提交的文件和外部 LFS 对象不会随版本保存。")));
        var name = new TextBox { Header = L.Text("产品版本名"), MaxLength = 120 };
        var notes = new TextBox { Header = L.Text("交付记录"), MaxLength = 2000, AcceptsReturn = true,
            Height = 82, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(name);
        body.Children.Add(notes);
        var dialog = ProductDialog(product.Name, body, L.Text("记录产品版本"));
        dialog.IsPrimaryButtonEnabled = false;
        name.TextChanging += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text) &&
            !product.Baselines.Any(b => b.Name.Equals(name.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ProductWorkAsync(L.Text("记录产品版本"), token =>
                catalog.CaptureAsync(product, name.Text, notes.Text, parts, token));
    }

    private async Task CompareProductAsync(ProductCatalog catalog, string product, ProductBaseline? from, ProductBaseline to)
    {
        var changes = await catalog.CompareAsync(from, to);
        string report = await Task.Run(() => ProductCatalog.Report(product, from, to, changes));
        string preview = report.Length <= 80000 ? report : report[..80000] + "\n" + L.Text("预览已截断，导出可查看完整报告。");
        var text = new TextBox { IsReadOnly = true, AcceptsReturn = true, Text = preview, TextWrapping = TextWrapping.Wrap,
            Height = Math.Clamp(frame.XamlRoot.Size.Height - 285, 180, 520) };
        Name(text, L.Text("交付报告"));
        var dialog = ProductDialog(L.Text("对比与交付报告"), text, L.Text("导出"));
        if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
            await ChooseTransferAsync(".txt", true, "FluentGit-product") is string file)
            await File.WriteAllTextAsync(file, report);
    }

    private async Task RestoreProductAsync(ProductCatalog catalog, ProductBaseline version)
    {
        if (await PickFolderAsync() is not string parent) return;
        string destination = Path.Combine(parent, "FluentGit-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(PartsTree(version.Parts));
        body.Children.Add(ProductHint(L.Text("在新目录创建独立仓库，检出已记录的提交并使用本地 product 分支。原仓库与远程地址保持不变。")));
        var path = new TextBox { Header = L.Text("新目录"), Text = destination };
        body.Children.Add(path);
        var dialog = ProductDialog(version.Name, body, L.Text("恢复到新目录"));
        path.TextChanging += (_, _) => dialog.IsPrimaryButtonEnabled = Path.IsPathFullyQualified(path.Text.Trim());
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        destination = Path.GetFullPath(path.Text.Trim());
        if (!await ProductWorkAsync(L.Text("恢复到新目录"), token => catalog.RestoreAsync(version, destination, token))) return;
        if (await DialogAsync(L.Text("恢复完成"), destination, L.Text("打开目录")))
            await Launcher.LaunchFolderPathAsync(destination);
    }
}
