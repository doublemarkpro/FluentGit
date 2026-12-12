using FluentGit.Core;
using FluentGit.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryPage
{
    private readonly DispatcherTimer snapshotTimer = new();
    private readonly CancellationTokenSource snapshotLifetime = new();
    private bool capturing;
    private string? snapshotResult;

    private void StartSnapshots()
    {
        if (Repository.IsBare) return;
        snapshotTimer.Tick += async (_, _) =>
        {
            if (!IsWorking && !capturing) await CaptureAsync();
        };
        SetInterval(EasyLocalData.For(Repository).SnapshotMinutes);
    }

    private void StopSnapshots()
    {
        snapshotTimer.Stop();
        snapshotLifetime.Cancel();
        simple?.FlushDraft();
    }

    private void SetInterval(int minutes)
    {
        snapshotTimer.Stop();
        if (minutes is not (1 or 5 or 15 or 30) || snapshotLifetime.IsCancellationRequested) return;
        snapshotTimer.Interval = TimeSpan.FromMinutes(minutes);
        snapshotTimer.Start();
    }

    private async Task CaptureAsync()
    {
        if (capturing) return;
        capturing = true;
        try
        {
            var result = await Repository.CaptureLocalSnapshotAsync(snapshotLifetime.Token);
            string action = result.Created ? L.Text("已保存快照") : L.Text("没有新的可保存内容");
            snapshotResult = DateTime.Now.ToString("HH:mm") + "  ·  " + action + "  ·  " +
                L.Format($"已选 {result.Files} 个文件，跳过 {result.Skipped} 个");
        }
        catch (OperationCanceledException) when (snapshotLifetime.IsCancellationRequested) { }
        catch (Exception ex) { snapshotResult = L.Text("保存快照失败") + "  ·  " + ex.Message; }
        finally { capturing = false; }
    }

    internal Task HealthAsync() => window.RunAsync(L.Text("工程体检"), async () =>
    {
        var health = await Repository.InspectProjectAsync(snapshotLifetime.Token);
        if (XamlRoot == null || snapshotLifetime.IsCancellationRequested) return;
        var body = new StackPanel { Spacing = 10, Width = Math.Clamp(XamlRoot.Size.Width - 125, 260, 590) };
        var title = health.Project.Types.Count == 0 ? Name : string.Join(" / ", health.Project.Types);
        body.Children.Add(Label(title + "  ·  " + health.Sync, 16, Ink, true));
        body.Children.Add(WrapEasy(L.Format($"{health.Files} 个文件 · 已检查 {health.CheckedEncoding} 个源码编码") +
            "\n" + L.Text("只检查本机记录。编码抽查最多 1000 个源码文件，每个不超过 1 MB。")));
        var list = new ListView { SelectionMode = ListViewSelectionMode.None,
            MaxHeight = Math.Clamp(XamlRoot.Size.Height - 440, 98, 250) };
        foreach (var issue in health.Warnings.Take(100)) list.Items.Add(WrapEasy(issue));
        if (health.Warnings.Count > 100) list.Items.Add(WrapEasy(L.Format($"另有 {health.Warnings.Count - 100} 条提醒")));
        if (health.Warnings.Count == 0) list.Items.Add(Label(L.Text("此次检查未发现异常。"), 13, Green));
        body.Children.Add(list);
        body.Children.Add(WrapEasy(L.Format($"建议忽略 {health.SuggestedIgnores.Count} 个尚未跟踪的编译产物。")));
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = L.Text("工程体检"), Content = body, CloseButtonText = L.Text("关闭"),
            PrimaryButtonText = health.SuggestedIgnores.Count > 0 ? L.Text("预览忽略建议") : "",
            DefaultButton = ContentDialogButton.Close };
        dialog.Resources["ContentDialogMaxWidth"] = 680d;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await SimpleModeView.ChooseIgnoreAsync(window, Repository, health.SuggestedIgnores.ToArray(), MutateAsync);
    }, true);

    internal Task SnapshotsAsync() => window.RunAsync(L.Text("本地快照"), async () =>
    {
        if (XamlRoot == null || snapshotLifetime.IsCancellationRequested) return;
        var token = snapshotLifetime.Token;
        var prefs = EasyLocalData.For(Repository);
        var layout = new StackPanel { Width = Math.Clamp(XamlRoot.Size.Width - 120, 280, 620), Spacing = 9 };
        layout.Children.Add(WrapEasy(L.Text("仅在仓库标签打开时自动保存未提交的工作文件。保留最近 20 份快照，保存在此工作树的 Git 管理目录中。")));
        layout.Children.Add(WrapEasy(L.Text("每份最多 100 个文件、共 16 MB。跳过超过 4 MB、已删除、冲突、忽略、编译产物及疑似敏感的文件。快照未加密。")));
        var controls = new Grid { ColumnSpacing = 8 };
        controls.ColumnDefinitions.Add(StarCol()); controls.ColumnDefinitions.Add(AutoCol());
        int[] minutes = [0, 1, 5, 15, 30];
        var frequency = new ComboBox
        {
            ItemsSource = new[] { L.Text("自动快照已关闭"), L.Text("每 1 分钟"), L.Text("每 5 分钟"), L.Text("每 15 分钟"), L.Text("每 30 分钟") },
            SelectedIndex = Math.Max(0, Array.IndexOf(minutes, prefs.SnapshotMinutes)), HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Chrome.Name(frequency, L.Text("自动快照间隔"));
        Place(controls, frequency);
        var now = new Button { Content = ActionContent(L.Text("立即保存快照"), "\uE74E") };
        Chrome.Name(now, L.Text("立即保存快照"));
        Place(controls, now, column: 1);
        layout.Children.Add(controls);
        var status = WrapEasy(snapshotResult ?? prefs.SaveError ?? "");
        layout.Children.Add(status);
        var history = new ComboBox { Header = L.Text("快照时间 · 文件数"), HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = L.Text("还没有快照") };
        layout.Children.Add(history);
        var files = new ListView { MaxHeight = Math.Clamp(XamlRoot.Size.Height - 500, 85, 260) };
        Chrome.Name(files, L.Text("快照文件"));
        layout.Children.Add(files);
        var dialog = new ContentDialog
        {
            Title = L.Text("本地快照") + "  ·  " + Name, Content = layout, XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            PrimaryButtonText = L.Text("预览并找回…"), CloseButtonText = L.Text("关闭"), IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Close
        };
        dialog.Resources["ContentDialogMaxWidth"] = 710d;
        frequency.SelectionChanged += (_, _) =>
        {
            if (frequency.SelectedIndex < 0) return;
            int old = prefs.SnapshotMinutes;
            prefs.SnapshotMinutes = minutes[frequency.SelectedIndex];
            if (!prefs.Save()) { prefs.SnapshotMinutes = old; status.Text = prefs.SaveError; return; }
            SetInterval(prefs.SnapshotMinutes);
            status.Text = frequency.SelectedItem?.ToString() ?? "";
        };
        IReadOnlyList<LocalSnapshot> snapshots = [];
        LocalSnapshot? Selection()
        {
            int i = history.SelectedIndex;
            return i >= 0 && i < snapshots.Count ? snapshots[i] : null;
        }
        history.SelectionChanged += (_, _) =>
        {
            files.ItemsSource = Selection()?.Paths;
            if (files.Items.Count != 0) files.SelectedIndex = 0;
        };
        files.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = files.SelectedItem != null;
        async Task Reload()
        {
            var updated = await Repository.LocalSnapshotsAsync(token);
            history.SelectedIndex = -1;
            snapshots = updated;
            history.ItemsSource = snapshots.Select(s => s.ToString()).ToArray();
            if (history.Items.Count > 0) history.SelectedIndex = 0;
        }
        await Reload();
        bool saving = false;
        dialog.Closing += (_, e) => e.Cancel = saving;
        now.Click += async (_, _) =>
        {
            if (capturing || saving) return;
            saving = true;
            now.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            status.Text = L.Text("正在保存快照…");
            try { await CaptureAsync(); status.Text = snapshotResult ?? ""; await Reload(); }
            catch (Exception ex) { status.Text = ex.Message; }
            finally
            {
                saving = false;
                now.IsEnabled = true;
                dialog.IsPrimaryButtonEnabled = files.SelectedItem != null;
            }
        };
        while (await dialog.ShowAsync() == ContentDialogResult.Primary && Selection() is LocalSnapshot selected &&
               files.SelectedItem is string file)
        {
            var review = await Repository.ReviewSnapshotFileAsync(selected, file, token);
            if (!await SimpleModeView.ConfirmFileAsync(XamlRoot, ActualTheme, review, selected.Created.ToLocalTime().ToString("g"))) continue;
            await MutateAsync(L.Text("恢复文件"), () => Repository.RestoreDiscardAsync(review));
            break;
        }
    });

    private static TextBlock WrapEasy(string text)
    {
        var label = Label(text, 13, Muted);
        label.TextWrapping = TextWrapping.Wrap;
        label.TextTrimming = TextTrimming.None;
        return label;
    }
}
