using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    internal Task ProductUpdateAsync(string product, string[] roots) =>
        RunAsync(L.Text("批量快进更新"), () => ProductDialogAsync(product, roots, null));

    internal Task ProductTagAsync(string product, string[] roots) =>
        RunAsync(L.Text("批量版本标记"), async () =>
        {
            var tag = await PromptAsync(L.Text("批量版本标记"), L.Text("统一标签名，例如 v2.6.0"), L.Text("预览"));
            if (tag != null) await ProductDialogAsync(product, roots, tag);
        });

    private async Task ProductDialogAsync(string product, string[] roots, string? tag)
    {
        bool update = tag == null;
        var action = update ? L.Text("批量快进更新") : L.Text("批量版本标记");
        using var cancellation = new CancellationTokenSource();
        var panel = new StackPanel { Width = Math.Clamp(frame.ActualWidth - 112, 245, 540), Spacing = 8 };
        var caption = Label(update ? L.Text("检查上游时只下载对象。确认后仅快进干净的本地分支，不合并分叉历史。") :
            L.Text("为所选仓库的当前提交创建本地标签，不覆盖已有标签，也不推送。"), 13, Muted);
        caption.TextWrapping = TextWrapping.Wrap;
        var summary = Label(L.Text("正在检查仓库…"), 13, Ink, true);
        summary.TextWrapping = TextWrapping.Wrap;
        var progressBar = new ProgressBar { IsIndeterminate = true };
        var list = new StackPanel { Padding = new(0, 0, 16, 0), Spacing = 4 };
        panel.Children.Add(Label(update ? product : $"{product}   ·   {tag}", 14, Ink, true));
        panel.Children.Add(caption);
        panel.Children.Add(summary);
        panel.Children.Add(progressBar);
        panel.Children.Add(new ScrollViewer { MaxHeight = Math.Clamp(frame.ActualHeight - 390, 110, 400), Content = list });
        var dialog = new ContentDialog
        {
            Title = action, XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Content = panel,
            PrimaryButtonText = update ? L.Text("快进所选仓库") : L.Text("创建本地标签"),
            IsPrimaryButtonEnabled = false, CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close
        };
        dialog.Resources["ContentDialogMaxWidth"] = panel.Width + 64;
        var rows = new Dictionary<ProductActionPlan, (CheckBox Box, TextBlock Detail)>();
        var running = false;
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Count()
        {
            var count = rows.Values.Count(row => row.Box.IsChecked == true);
            summary.Text = L.Format($"已选仓库 {count}/{rows.Count}");
            dialog.IsPrimaryButtonEnabled = count > 0;
        }
        void AddRow(ProductActionPlan plan)
        {
            var row = new Grid { ColumnSpacing = 6, Padding = new(0, 5, 0, 8), BorderBrush = Brush(Line), BorderThickness = new(0, 0, 0, 1) };
            row.ColumnDefinitions.Add(AutoCol());
            row.ColumnDefinitions.Add(StarCol());
            var box = new CheckBox { MinWidth = 26, Width = 26, IsEnabled = plan.Skip == null, IsChecked = plan.Skip == null };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, plan.Root);
            box.Click += (_, _) => Count();
            var block = new StackPanel { Spacing = 2 };
            var title = Path.GetFileName(Path.TrimEndingDirectorySeparator(plan.Root));
            block.Children.Add(Label(plan.Branch == null ? title : $"{title}   ·   {plan.Branch}   {plan.Head![..8]}", 14, Ink, true));
            var path = Label(plan.Root, 12, Muted);
            ToolTipService.SetToolTip(path, plan.Root);
            block.Children.Add(path);
            if (plan.Address != null)
            {
                var address = Label(plan.Address, 12, Muted);
                ToolTipService.SetToolTip(address, plan.Address);
                block.Children.Add(address);
            }
            var detail = Label(plan.Skip ?? (update ? $"→  {plan.Upstream}   {plan.Tip![..8]}" : $"→  {tag}"), 13, plan.Skip == null ? Green : Muted);
            detail.TextWrapping = TextWrapping.Wrap;
            block.Children.Add(detail);
            Place(row, box);
            Place(row, block, column: 1);
            list.Children.Add(row);
            rows.Add(plan, (box, detail));
        }
        dialog.Closing += (_, args) =>
        {
            cancellation.Cancel();
            if (!running) return;
            args.Cancel = true;
            summary.Text = L.Text("正在停止…");
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (running) return;
            running = true;
            dialog.IsPrimaryButtonEnabled = false;
            foreach (var row in rows.Values) row.Box.IsEnabled = false;
            var selected = rows.Where(pair => pair.Value.Box.IsChecked == true).Select(pair => pair.Key).ToArray();
            progressBar.IsIndeterminate = false;
            progressBar.Maximum = selected.Length;
            progressBar.Visibility = Visibility.Visible;
            summary.Text = L.Text("正在重新检查并执行…");
            int succeeded = 0;
            try
            {
                foreach (var plan in selected)
                {
                    var result = (await GitRepository.ApplyProductAsync([plan], cancellation.Token)).Single();
                    var entry = StartActivity($"{action} · {product}");
                    entry.Result = result.Kind switch
                    {
                        ProductResultKind.Applied => L.Text("完成"),
                        ProductResultKind.Skipped => L.Text("已跳过"),
                        ProductResultKind.Canceled => L.Text("已取消"),
                        _ => L.Text("失败")
                    };
                    entry.Detail = $"{plan.Root} · {plan.Branch} · {plan.Head![..8]} → {tag ?? plan.Tip![..8]} · {result.Message}";
                    entry.Finished = DateTimeOffset.Now;
                    var detail = rows[plan].Detail;
                    detail.Text = $"{entry.Result} · {result.Message}";
                    detail.Foreground = Brush(result.Kind == ProductResultKind.Applied ? Green : Ink);
                    if (result.Kind == ProductResultKind.Applied) succeeded++;
                    if (result.Kind is ProductResultKind.Applied or ProductResultKind.Failed) changed.Add(plan.Root);
                    progressBar.Value++;
                }
                summary.Text = L.Format($"已完成 {succeeded}/{selected.Length}，各仓库结果已记录到任务中心。");
            }
            catch (Exception ex) { summary.Text = ex.Message; }
            finally
            {
                running = false;
                progressBar.Visibility = Visibility.Collapsed;
                dialog.PrimaryButtonText = "";
                dialog.CloseButtonText = L.Text("关闭");
            }
        };
        var showing = dialog.ShowAsync();
        try
        {
            var plans = await GitRepository.ReviewProductAsync(roots, tag, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
            {
                foreach (var plan in plans) AddRow(plan);
                progressBar.Visibility = Visibility.Collapsed;
                Count();
                if (!dialog.IsPrimaryButtonEnabled)
                {
                    dialog.PrimaryButtonText = "";
                    dialog.CloseButtonText = L.Text("关闭");
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            progressBar.Visibility = Visibility.Collapsed;
            summary.Text = ex.Message;
        }
        await showing;
        foreach (var session in sessions.Where(s => changed.Contains(s.Repository.Root)).ToArray())
            await session.RefreshSafelyAsync();
    }
}
