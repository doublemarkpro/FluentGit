using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private static readonly int[] fetchIntervals = [0, 15, 30, 60, 120];
    private DispatcherTimer? fetchTimer;
    private CancellationTokenSource? fetchRequest;

    private void StartScheduledFetch()
    {
        fetchTimer?.Stop();
        fetchRequest?.Cancel();
        if (stopped || Settings.FetchMinutes <= 0 || !fetchIntervals.Contains(Settings.FetchMinutes) ||
            Settings.FetchSubscriptions.Count == 0) return;
        fetchTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Settings.FetchMinutes) };
        fetchTimer.Tick += async (sender, _) =>
        {
            if (!ReferenceEquals(sender, fetchTimer) || stopped || busyCount > 0 || DialogIsOpen() || sessions.Any(s => s.IsWorking)) return;
            await ScheduledFetchAsync(Settings.FetchSubscriptions);
        };
        fetchTimer.Start();
    }

    private static FetchSubscription Pin(BatchFetchTarget target) => new(target.Root, target.Remote, target.AddressHash);

    private async Task FetchScheduleAsync()
    {
        var roots = sessions.Select(s => s.Repository.Root).Concat(recent.Paths)
            .Concat(Settings.ActivityRepositories.Keys).Concat(Settings.FavoriteProjects)
            .Concat(Settings.FetchSubscriptions.Select(s => s.Root)).Distinct(StringComparer.OrdinalIgnoreCase);
        var body = new StackPanel { Width = Math.Clamp(frame.ActualWidth - 152, 255, 540), Spacing = 10 };
        var interval = new ComboBox { ItemsSource = fetchIntervals.Select(m => m == 0 ? L.Text("关闭") : L.Format($"每 {m} 分钟")).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(fetchIntervals, Settings.FetchMinutes)) };
        var hint = Label(L.Text("仅在 FluentGit 运行且空闲时更新远程跟踪分支，不合并、不推送。远程地址或范围更改后需重新勾选。"), 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        var state = Label(L.Text("正在检查本地远程设置…"), 13, Ink, true);
        state.TextWrapping = TextWrapping.Wrap;
        var options = new StackPanel { Spacing = 4, Padding = new(0,0,18,0) };
        body.Children.Add(hint); body.Children.Add(interval); body.Children.Add(state);
        body.Children.Add(new ScrollViewer { MaxHeight = Math.Clamp(frame.ActualHeight - 416, 100, 324), Content = options });
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, Title = L.Text("定时获取"), RequestedTheme = frame.ActualTheme,
            Content = body, PrimaryButtonText = L.Text("保存"), SecondaryButtonText = L.Text("仅运行一次"), CloseButtonText = L.Text("取消"),
            IsPrimaryButtonEnabled = false, IsSecondaryButtonEnabled = false };
        dialog.Resources["ContentDialogMaxWidth"] = body.Width + 60;
        var choices = new Dictionary<CheckBox, FetchSubscription>();
        FetchSubscription[] Selected() => choices.Where(p => p.Key.IsChecked == true).Select(p => p.Value).ToArray();
        void Update()
        {
            var count = Selected().Length;
            state.Text = choices.Count == 0 ? L.Text("没有可批量获取的远程。") : L.Format($"已选远程 {count}/{choices.Count}");
            dialog.IsPrimaryButtonEnabled = interval.SelectedIndex == 0 || count > 0;
            dialog.IsSecondaryButtonEnabled = count > 0 && fetchRequest == null;
        }
        using var request = new CancellationTokenSource();
        dialog.Closing += (_, _) => request.Cancel();
        var showing = dialog.ShowAsync();
        try
        {
            var targets = await GitRepository.ReviewBatchFetchAsync(roots, request.Token);
            foreach (var target in targets)
            {
                string title = $"{Path.GetFileName(target.Root)}  ·  {target.Remote}  {target.Branch}";
                var desc = Label(target.Error ?? target.Address, 12, Muted);
                desc.TextWrapping = TextWrapping.Wrap;
                var label = new StackPanel(); label.Children.Add(Label(title, 14, Ink, true)); label.Children.Add(desc);
                var check = new CheckBox { Content = label, IsEnabled = target.Error == null };
                ToolTipService.SetToolTip(check, target.Root);
                if (target.Error == null)
                {
                    var pin = Pin(target);
                    check.IsChecked = Settings.FetchSubscriptions.Contains(pin);
                    choices.Add(check, pin);
                    check.Click += (_, _) => Update();
                }
                options.Children.Add(check);
            }
            interval.SelectionChanged += (_, _) => Update();
            Update();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { state.Text = ex.Message; }
        var action = await showing;
        if (action == ContentDialogResult.Secondary)
        {
            var job = ScheduledFetchAsync(Selected());
            await ActivityAsync();
            await job;
        }
        if (action != ContentDialogResult.Primary) return;
        Settings.FetchMinutes = fetchIntervals[interval.SelectedIndex];
        Settings.FetchSubscriptions = Settings.FetchMinutes == 0 ? [] : [.. Selected()];
        Settings.Save();
        StartScheduledFetch();
    }

    private async Task ScheduledFetchAsync(IReadOnlyList<FetchSubscription> pins)
    {
        if (stopped || fetchRequest != null || pins.Count == 0) return;
        using var request = new CancellationTokenSource();
        fetchRequest = request;
        var entry = StartActivity(L.Text("定时获取"));
        entry.Cancellation = request;
        try
        {
            var approved = pins.ToHashSet();
            var review = await GitRepository.ReviewBatchFetchAsync(pins.Select(s => s.Root), request.Token);
            var targets = review.Where(r => r.Error == null && approved.Contains(Pin(r))).ToArray();
            int skipped = pins.Count - targets.Length;
            int done = 0;
            var progress = new Progress<BatchFetchResult>(_ =>
            {
                if (entry.Finished == null) entry.Detail = L.Format($"正在获取 {++done}/{targets.Length}");
            });
            var results = await GitRepository.FetchBatchAsync(targets, progress, request.Token);
            request.Token.ThrowIfCancellationRequested();
            var failures = results.Where(r => r.Error != null).ToArray();
            entry.Detail = L.Format($"成功 {results.Count - failures.Length} · 失败 {failures.Length} · 跳过 {skipped}");
            if (skipped > 0) entry.Detail += "  " + L.Text("请重新检查定时获取设置。");
            if (failures.Length > 0)
            {
                entry.Detail += "\n" + string.Join("\n", failures.Select(r => $"{Path.GetFileName(r.Target.Root)} / {r.Target.Remote} · {r.Error}"));
                var failed = failures.Select(r => Pin(r.Target)).ToArray();
                entry.Retry = () => ScheduledFetchAsync(failed);
            }
            entry.Result = failures.Length + skipped == 0 ? L.Text("完成") : L.Text("部分未完成");
        }
        catch (OperationCanceledException) { entry.Result = L.Text("已取消"); }
        catch (Exception) { entry.Result = L.Text("失败"); entry.Detail = L.Text("请重新检查定时获取设置。"); }
        finally { fetchRequest = null; entry.Cancellation = null; entry.Finished = DateTimeOffset.Now; }
    }
}
