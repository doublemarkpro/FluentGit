using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal static class BatchFetchDialog
{
    internal static async Task<bool> ShowAsync(FrameworkElement owner, string[] roots)
    {
        using var request = new CancellationTokenSource();
        var root = owner.XamlRoot;
        var body = new StackPanel { Width = Math.Clamp(root.Size.Width - 108, 220, 548), Spacing = 9 };
        var hint = Label(L.Text("只获取勾选的远程分支，不会拉取、推送或清理分支。相同远程的关联工作树只获取一次。"), 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        var state = Label(L.Text("正在检查本地远程设置…"), 13, Ink, true);
        state.TextWrapping = TextWrapping.Wrap;
        var all = new CheckBox { Content = L.Text("全选"), Visibility = Visibility.Collapsed };
        var status = new Grid { ColumnSpacing = 8 };
        status.ColumnDefinitions.Add(AutoCol()); status.ColumnDefinitions.Add(StarCol());
        Place(status, all); Place(status, state, column: 1);
        var progress = new ProgressBar { IsIndeterminate = true };
        var items = new StackPanel { Spacing = 2, Padding = new(0, 0, 16, 0) };
        body.Children.Add(hint); body.Children.Add(status); body.Children.Add(progress);
        body.Children.Add(new ScrollViewer { Content = items, MaxHeight = Math.Clamp(root.Size.Height - 370, 108, 372) });
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = L.Text("批量获取"), Content = body, RequestedTheme = owner.ActualTheme,
            PrimaryButtonText = L.Text("获取所选"), IsPrimaryButtonEnabled = false, CloseButtonText = L.Text("取消")
        };
        dialog.Resources["ContentDialogMaxWidth"] = body.Width + 64;
        var choices = new Dictionary<BatchFetchTarget, (CheckBox Check, TextBlock Message)>();
        bool reviewing = true, running = false, attempted = false;
        void Count()
        {
            int checkedCount = choices.Count(row => row.Value.Check.IsChecked == true);
            all.IsChecked = checkedCount == 0 ? false : checkedCount == choices.Count ? true : null;
            dialog.IsPrimaryButtonEnabled = !reviewing && checkedCount > 0;
            state.Text = choices.Count == 0 ? L.Text("没有可批量获取的远程。") : L.Format($"已选远程 {checkedCount}/{choices.Count}");
        }
        all.Click += (_, _) =>
        {
            bool select = choices.Any(row => row.Value.Check.IsChecked != true);
            foreach (var row in choices.Values) row.Check.IsChecked = select;
            Count();
        };
        dialog.Closing += (_, e) =>
        {
            if (running)
            {
                e.Cancel = true;
                state.Text = L.Text("正在停止…");
            }
            request.Cancel();
        };
        void ShowResult(BatchFetchResult result)
        {
            var label = choices[result.Target].Message;
            label.Foreground = Brush(result.Canceled ? Muted : result.Error == null ? Green : "#913C38");
            label.Text = result.Canceled ? L.Text("已取消") : result.Error ?? L.Text("获取成功");
        }
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            if (running || request.IsCancellationRequested) return;
            var targets = choices.Where(row => row.Value.Check.IsChecked == true).Select(row => row.Key).ToArray();
            if (targets.Length == 0) return;
            running = attempted = true;
            dialog.IsPrimaryButtonEnabled = false;
            dialog.PrimaryButtonText = "";
            dialog.CloseButtonText = L.Text("停止");
            all.Visibility = Visibility.Collapsed;
            progress.Visibility = Visibility.Visible;
            progress.Maximum = targets.Length;
            progress.Value = 0;
            int done = 0;
            state.Text = L.Format($"正在获取 {done}/{targets.Length}");
            foreach (var row in choices.Values)
            {
                row.Check.IsEnabled = false;
                if (row.Check.IsChecked == true) row.Message.Text = L.Text("等待获取…");
            }
            var updates = new Progress<BatchFetchResult>(result =>
            {
                if (!running) return;
                ShowResult(result);
                progress.Value = ++done;
                if (!request.IsCancellationRequested) state.Text = L.Format($"正在获取 {done}/{targets.Length}");
            });
            try
            {
                var results = await GitRepository.FetchBatchAsync(targets, updates, request.Token);
                foreach (var result in results) ShowResult(result);
                int canceled = results.Count(r => r.Canceled);
                int failed = results.Count(r => r.Error != null);
                state.Text = L.Format($"成功 {results.Count - failed - canceled} · 失败 {failed} · 取消 {canceled}");
                if (failed > 0 && !request.IsCancellationRequested)
                {
                    foreach (var item in results)
                        choices[item.Target].Check.IsChecked = item.Error != null && !item.Canceled;
                    dialog.PrimaryButtonText = L.Text("重试失败项");
                    dialog.IsPrimaryButtonEnabled = true;
                }
            }
            catch (Exception ex) { state.Text = ex.Message; }
            finally
            {
                running = false;
                progress.Visibility = Visibility.Collapsed;
                dialog.CloseButtonText = L.Text("关闭");
            }
        };

        var showing = dialog.ShowAsync();
        try
        {
            var review = await GitRepository.ReviewBatchFetchAsync(roots, request.Token);
            foreach (var target in review)
            {
                request.Token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target.Root));
                var title = (name.Length == 0 ? target.Root : name) + (target.Remote.Length == 0 ? "" : "  →  " + target.Remote);
                if (target.Branch is not ("" or "*")) title += "/" + target.Branch;
                if (target.Worktrees > 1) title += "  ·  " + L.Format($"{target.Worktrees} 个工作树");
                var check = new CheckBox { IsEnabled = target.Error == null, MinWidth = 0, Width = 28 };
                Chrome.Name(check, title);
                var text = new StackPanel { Spacing = 2 };
                text.Children.Add(Label(title, 14, Ink, true));
                var details = target.Root + (target.Error == null ? "\n" + target.Address : "");
                var address = Label(details, 12, Muted);
                text.Children.Add(address);
                var message = Label(target.Error ?? "", 12, Muted);
                message.TextWrapping = TextWrapping.Wrap;
                text.Children.Add(message);
                var line = new Grid { Padding = new(4, 7, 4, 7), ColumnSpacing = 4,
                    BorderBrush = Brush(Line), BorderThickness = new(0, 1, 0, 0) };
                line.ColumnDefinitions.Add(AutoCol()); line.ColumnDefinitions.Add(StarCol());
                Place(line, check); Place(line, text, column: 1);
                ToolTipService.SetToolTip(line, title + "\n" + details);
                items.Children.Add(line);
                if (target.Error == null)
                {
                    check.Click += (_, _) => Count();
                    text.Tapped += (_, _) =>
                    {
                        if (!attempted) { check.IsChecked = check.IsChecked != true; Count(); }
                    };
                    choices[target] = (check, message);
                }
                if (items.Children.Count % 30 == 0) await Task.Delay(1, request.Token);
            }
            reviewing = false;
            if (choices.Count > 0) all.Visibility = Visibility.Visible;
            Count();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { state.Text = ex.Message; }
        finally
        {
            progress.IsIndeterminate = false;
            progress.Visibility = Visibility.Collapsed;
        }
        await showing;
        return attempted;
    }
}
