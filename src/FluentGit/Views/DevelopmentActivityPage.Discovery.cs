using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class DevelopmentActivityPage
{
    private CancellationTokenSource? scanning;

    private async void ScanClicked(object sender, RoutedEventArgs args) => await window.RunAsync(L.Text("批量添加仓库"), async () =>
    {
        if (scanning != null || await window.PickFolderAsync() is not string folder || Visibility != Visibility.Visible) return;
        using var request = new CancellationTokenSource();
        scanning = request;
        try
        {
            var paths = await ChooseRepositoriesAsync(folder, request);
            if (paths.Length > 0 && Visibility == Visibility.Visible) await AddProjectsAsync(paths);
        }
        finally { scanning = null; }
    });

    private async Task<string[]> ChooseRepositoriesAsync(string folder, CancellationTokenSource request)
    {
        var body = new StackPanel { Spacing = 8, Width = Math.Clamp(ActualWidth - 100, 160, 440) };
        var location = Label(folder, 13, Muted);
        location.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(location);
        var status = Label(L.Text("正在扫描 Git 仓库…"), 13);
        status.TextWrapping = TextWrapping.Wrap;
        var progress = new ProgressBar { IsIndeterminate = true, Minimum = 0, Maximum = 100 };
        ToolTipService.SetToolTip(progress, L.Text("按已发现的目录估算，发现更多子目录时会调整。"));
        var scanningPath = Label("", 12, Muted);
        scanningPath.TextWrapping = TextWrapping.Wrap;
        scanningPath.MaxLines = 2;
        body.Children.Add(status);
        body.Children.Add(progress);
        body.Children.Add(scanningPath);
        var selectAll = new CheckBox { Content = L.Text("全选"), Visibility = Visibility.Collapsed };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, Visibility = Visibility.Collapsed,
            IsMultiSelectCheckBoxEnabled = true, MaxHeight = Math.Clamp(ActualHeight * .4, 90, 320) };
        Chrome.Name(list, L.Text("可添加的仓库"));
        body.Children.Add(selectAll);
        body.Children.Add(list);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("批量添加仓库"),
            Content = body, PrimaryButtonText = L.Text("添加所选仓库"), CloseButtonText = L.Text("取消"), IsPrimaryButtonEnabled = false };
        list.SelectionChanged += (_, _) =>
        {
            int count = list.SelectedItems.Count;
            dialog.IsPrimaryButtonEnabled = count > 0;
            selectAll.IsChecked = count == 0 ? false : count == list.Items.Count ? true : null;
        };
        selectAll.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == list.Items.Count) list.SelectedItems.Clear();
            else list.SelectAll();
        };
        dialog.Closing += (_, _) => request.Cancel();
        var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var showing = dialog.ShowAsync();
        bool scanningNow = true;
        var updates = new Progress<RepositoryScanProgress>(p =>
        {
            if (!scanningNow || request.IsCancellationRequested) return;
            progress.IsIndeterminate = false;
            progress.Value = p.EstimatedPercent;
            status.Text = L.Format($"约 {p.EstimatedPercent}% · 已扫描 {p.Scanned} 个目录 · 待扫描 {p.Remaining} 个 · 发现 {p.Repositories} 个仓库");
            string relative = Path.GetRelativePath(folder, p.Directory);
            scanningPath.Text = relative == "." ? p.Directory : relative;
            ToolTipService.SetToolTip(scanningPath, p.Directory);
        });
        try
        {
            var result = await RepositoryDiscovery.ScanAsync(folder, request.Token, updates);
            if (!request.IsCancellationRequested)
            {
                foreach (var path in result.Roots.Where(path => !Projects.ContainsKey(path)))
                {
                    var relative = Path.GetRelativePath(folder, path);
                    candidates.Add(relative == "." ? path : relative, path);
                }
                status.Text = candidates.Count > 0 ? L.Text("勾选要加入统计的仓库。") : L.Text("没有可添加的新仓库。");
                int known = result.Roots.Count - candidates.Count;
                if (known > 0) status.Text += " " + L.Format($"已添加 {known} 个仓库。");
                if (result.Skipped > 0) status.Text += " " + L.Format($"有 {result.Skipped} 个目录无法读取。");
                list.ItemsSource = candidates.Keys.ToArray();
                if (candidates.Count > 0) selectAll.Visibility = list.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            scanningNow = false;
            progress.IsIndeterminate = false;
            scanningPath.Visibility = progress.Visibility = Visibility.Collapsed;
        }
        return await showing == ContentDialogResult.Primary
            ? list.SelectedItems.Cast<string>().Select(label => candidates[label]).ToArray() : [];
    }
}
