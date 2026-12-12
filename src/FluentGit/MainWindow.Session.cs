using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using System.Diagnostics;
using System.Text.Json;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private sealed record TabState(string Root, string View);
    private sealed record TabSession(int Active, TabState[] Tabs);
    // A PID can be reused after a crash. Keep the old journal until restoration finishes.
    private readonly string journal = Path.Combine(ClientSettings.Folder, $"session-{Environment.ProcessId}-{Guid.NewGuid():N}.json");
    private bool sessionReady, stopped, restoring;
    private readonly AsyncLocal<ActivityEntry?> operationScope = new();

    internal void Checkpoint()
    {
        if (!sessionReady || stopped || restoring) return;
        try
        {
            Directory.CreateDirectory(ClientSettings.Folder);
            var session = new TabSession(current == null ? -1 : sessions.IndexOf(current),
                sessions.Select(s => new TabState(s.Repository.Root, s.SavedView)).ToArray());
            File.WriteAllBytes(journal + ".tmp", JsonSerializer.SerializeToUtf8Bytes(session));
            File.Move(journal + ".tmp", journal, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    private void EndSession()
    {
        stopped = true;
        fetchTimer?.Stop();
        fetchRequest?.Cancel();
        try { File.Delete(journal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    private async Task RestoreInterruptedAsync()
    {
        if (!Directory.Exists(ClientSettings.Folder)) return;
        foreach (var file in new DirectoryInfo(ClientSettings.Folder).EnumerateFiles("session-*.json")
            .OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (file.FullName.Equals(journal, StringComparison.OrdinalIgnoreCase)) continue;
            var id = Path.GetFileNameWithoutExtension(file.Name)[8..].Split('-', 2);
            if (!int.TryParse(id[0], out int pid) || pid <= 0 ||
                (id.Length > 1 && !Guid.TryParseExact(id[1], "N", out _))) continue;
            try { using var other = Process.GetProcessById(pid); if (pid != Environment.ProcessId && !other.HasExited) continue; }
            catch (ArgumentException) { }
            if (file.Length > 1_000_000) continue;
            TabSession? state;
            try { state = JsonSerializer.Deserialize<TabSession>(await File.ReadAllBytesAsync(file.FullName)); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { continue; }
            if (stopped) return;
            if (state?.Tabs is not { Length: > 0 } tabs ||
                tabs.Any(t => t == null || string.IsNullOrWhiteSpace(t.Root) || !Path.IsPathFullyQualified(t.Root))) continue;
            bool resume = await DialogAsync(L.Text("上次会话意外中断"), L.Format($"重新打开 {tabs.Length} 个仓库标签？已保存的提交草稿会随仓库恢复。"), L.Text("恢复会话"));
            if (resume) await RestoreSessionsAsync(tabs.Select(t => t.Root).ToArray(), state.Active, tabs);
            if (!stopped) file.Delete();
            break;
        }
    }

    // Restore the active workspace first. Other tabs only resolve the Git root;
    // they don't run status, history or submodule queries until activated.
    private async Task RestoreSessionsAsync(string[] paths, int active, TabState[]? previous = null)
    {
        restoring = true;
        var failed = new List<string>();
        try
        {
            var ordered = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var index in Enumerable.Range(0, paths.Length).OrderBy(i => i == active ? 0 : 1))
            {
                if (stopped) return;
                try
                {
                    var path = paths[index];
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    var token = timeout.Token;
                    var repo = await Task.Run(() => GitRepository.OpenAsync(path, token), token).WaitAsync(token);
                    if (stopped) return;
                    if (!ordered.TryAdd(repo.Root, index)) continue;
                    var session = sessions.FirstOrDefault(r => StringComparer.OrdinalIgnoreCase.Equals(r.Repository.Root, repo.Root));
                    if (session == null)
                    {
                        session = new RepositoryPage(this, repo) { Visibility = Visibility.Collapsed };
                        session.RestoreView(previous?[index].View);
                        sessions.Add(session);
                        pages.Children.Add(session);
                    }
                    if (active == index) await ActivateAsync(session);
                }
                catch (Exception ex) when (ex is IOException or GitException or UnauthorizedAccessException or ArgumentException or
                                           OperationCanceledException or System.ComponentModel.Win32Exception)
                { failed.Add(Path.GetFileName(paths[index])); }
            }
            if (stopped) return;
            if (previous != null || sessions.Count == ordered.Count)
            {
                var sorted = sessions.OrderBy(s => ordered.GetValueOrDefault(s.Repository.Root, int.MaxValue)).ToList();
                sessions.Clear(); sessions.AddRange(sorted);
            }
            if (current == null && homePage == null) ShowHome();
            else DrawTabs();
            if (failed.Count > 0)
            {
                message.Title = L.Text("部分仓库未能重新打开");
                message.Severity = InfoBarSeverity.Warning;
                message.Message = string.Join(" · ", failed.Take(6));
                message.IsOpen = true;
            }
        }
        finally { restoring = false; Checkpoint(); }
    }

    private async Task ActivityAsync()
    {
        var dialog = new ContentDialog { Title = L.Text("任务中心"), CloseButtonText = L.Text("关闭"),
            XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme };
        var log = new StackPanel { Spacing = 8, Width = Math.Clamp(frame.ActualWidth - 156, 255, 570), Padding = new(0,0,14,0) };
        dialog.Resources["ContentDialogMaxWidth"] = 650d;
        dialog.Content = new ScrollViewer { Content = log, MaxHeight = Math.Clamp(frame.ActualHeight - 268, 140, 488) };
        Func<Task>? retry = null;
        var update = new List<Action>();
        foreach (var e in activityLog.Where(e => e.Label != L.Text("任务中心…") && e.Label != L.Text("定时获取…"))
            .OrderBy(e => e.Finished != null))
        {
            var row = new Grid { ColumnSpacing = 8, BorderThickness = new(0,0,0,1), BorderBrush = Brush(Line), Padding = new(0,3,0,8) };
            row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(AutoCol());
            var block = new StackPanel { Spacing = 3 };
            var title = Label("", 14, Ink, true);
            var summary = Label("", 12, Muted);
            summary.TextWrapping = TextWrapping.Wrap; summary.IsTextSelectionEnabled = true;
            block.Children.Add(title); block.Children.Add(summary);
            var stop = new Button();
            stop.Click += (_, _) =>
            {
                if (e.Cancellation is { } cancel) cancel.Cancel();
                else if (e.Retry != null) { retry = e.Retry; dialog.Hide(); }
            };
            Place(row, block); Place(row, stop, column: 1);
            void Display()
            {
                var time = (e.Finished ?? DateTimeOffset.Now) - e.Started;
                title.Text = $"{e.Started:HH:mm:ss}    {e.Label}    {e.Result}    {time.TotalSeconds:F1} s";
                summary.Text = string.Join(" · ", new[] { e.Repo, e.Detail }.Where(s => !string.IsNullOrWhiteSpace(s)));
                summary.Visibility = summary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                stop.Content = e.Cancellation != null ? L.Text("取消") : L.Text("重试");
                stop.Visibility = e.Cancellation != null || e.Retry != null && e.Finished != null && e.Result != L.Text("完成")
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            Display();
            if (e.Finished == null) update.Add(Display);
            log.Children.Add(row);
        }
        if (log.Children.Count == 0) log.Children.Add(Label(L.Text("当前会话暂无操作记录。")));
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(.5) };
        tick.Tick += (_, _) => update.ForEach(action => action());
        if (update.Count > 0) tick.Start();
        try { await dialog.ShowAsync(); } finally { tick.Stop(); }
        if (retry != null) await retry();
    }

    private async Task DiagnosticsAsync()
    {
        var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "FluentGit-diagnostics.json", DefaultFileExtension = ".json" };
        picker.FileTypeChoices.Add("JSON", [".json"]);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        // Strict allow-list: do not export command arguments, paths, error messages or source text.
        var data = new
        {
            AppVersion, OS = Environment.OSVersion.Version.ToString(), Runtime = Environment.Version.ToString(),
            Settings.Language, Settings.Theme, Settings.Zoom, Tabs = sessions.Count, Settings.TraceGit,
            Tasks = activityLog.Select(a => new { a.Started, a.Finished, failed = a.Result == L.Text("失败"), canceled = a.Result == L.Text("已取消") }).ToArray(),
            Git = GitDiagnostics.Snapshot().Select(i => new { i.Started, i.Duration, i.ExitCode,
                Command = i.Command.Length < 32 && i.Command.All(c => c is >= 'a' and <= 'z' or ' ' or '-') ? i.Command : "git" })
        };
        await File.WriteAllBytesAsync(file.Path, JsonSerializer.SerializeToUtf8Bytes(data, new JsonSerializerOptions { WriteIndented = true }));
        await NoticeAsync(L.Text("诊断报告已保存"), L.Text("报告只含运行环境、任务耗时和 Git 命令概要，不含仓库路径、提交说明或命令参数。"));
    }
}
