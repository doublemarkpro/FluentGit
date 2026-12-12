using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private static readonly HttpClient Releases = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static string AppVersion => typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    private bool IncludePreviews => Settings.IncludePreviewUpdates ?? AppVersion.Contains('-');
    private bool checkingForUpdates;

    private async Task CheckForUpdatesAsync()
    {
        if (checkingForUpdates) return;
        using var cancellation = new CancellationTokenSource();
        using var lifetime = new CancellationTokenSource();
        var ring = new ProgressRing { IsActive = true, Width = 24, Height = 24 };
        var statusText = new TextBlock { Text = L.Text("正在从 GitHub 检查更新…"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(statusText, AutomationLiveSetting.Polite);
        var statusRow = new Grid { ColumnSpacing = 10 };
        statusRow.ColumnDefinitions.Add(Chrome.AutoCol()); statusRow.ColumnDefinitions.Add(Chrome.StarCol());
        Chrome.Place(statusRow, ring); Chrome.Place(statusRow, statusText, column: 1);
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
        var notes = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
        var noteScroll = new ScrollViewer { Content = notes, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var details = new StackPanel { Spacing = 5, Visibility = Visibility.Collapsed };
        details.Children.Add(Chrome.Label(L.Text("更新说明"), 14, Chrome.Ink, true));
        details.Children.Add(new Border { Child = noteScroll, Background = Chrome.Brush(Chrome.CanvasColor),
            BorderBrush = Chrome.Brush(Chrome.Line), BorderThickness = new(1), CornerRadius = new(6), Padding = new(12, 8, 12, 8) });
        var releaseLink = new HyperlinkButton { Content = L.Text("在 GitHub 查看发布说明"), Visibility = Visibility.Collapsed };
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Chrome.Label($"FluentGit {AppVersion}  ·  " + (IncludePreviews ? L.Text("稳定版和预发布版") : L.Text("稳定版")), 13, Chrome.Muted));
        body.Children.Add(statusRow); body.Children.Add(progress); body.Children.Add(details); body.Children.Add(releaseLink);
        var dialog = new ContentDialog { XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme, Title = L.Text("检查更新"),
            Content = body, CloseButtonText = L.Text("取消") };
        PublishedRelease? release = null;
        var transfer = new InstallerTransfer();
        string backup = Path.Combine(ClientSettings.Folder, $"before-update-{AppVersion}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        DirectoryInfo? downloadFolder = null;
        string? verified = null;
        bool launchInstaller = false;
        bool handedOff = false;
        bool downloadNext = false;
        int attempt = 0;
        async Task LoadAsync(bool download)
        {
            var current = ++attempt;
            downloadNext = download;
            dialog.IsPrimaryButtonEnabled = false;
            dialog.CloseButtonText = L.Text("取消");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(download ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(20));
            try
            {
                if (download && release != null)
                {
                    downloadFolder ??= Directory.CreateTempSubdirectory("FluentGit-update-");
                    progress.Value = release.InstallerSize > 0 ? 100d * transfer.ResumeBytes / release.InstallerSize : 0;
                    progress.IsIndeterminate = release.InstallerSize <= 0;
                    progress.Visibility = Visibility.Visible;
                    statusText.Text = transfer.ResumeBytes > 0 ? L.Text("正在继续下载并校验安装包…") : L.Text("正在下载并校验安装包…");
                    var meter = new Progress<int>(p =>
                    {
                        if (cancellation.IsCancellationRequested || current != attempt) return;
                        progress.IsIndeterminate = p < 0;
                        if (p >= 0) progress.Value = p;
                    });
                    verified = await release.DownloadAsync(Releases, downloadFolder.FullName, meter, timeout.Token, transfer);
                    if (cancellation.IsCancellationRequested) return;
                    statusText.Text = L.Text("下载完成，SHA256 校验通过。") + "\n" +
                        L.Text("启动安装前会备份配置、工作区及已保存的草稿。可通过「配置备份与导入」使用备份中的 profile.json。") + "\n" + backup;
                    statusText.IsTextSelectionEnabled = true;
                    dialog.PrimaryButtonText = L.Text("打开安装向导");
                }
                else
                {
                    transfer.Dispose();
                    release = null;
                    dialog.Title = L.Text("检查更新");
                    statusRow.ColumnSpacing = 10;
                    ring.IsActive = true; ring.Visibility = Visibility.Visible;
                    dialog.PrimaryButtonText = "";
                    releaseLink.Visibility = details.Visibility = Visibility.Collapsed;
                    statusText.Text = L.Text("正在从 GitHub 检查更新…");
                    release = await PublishedRelease.LatestAsync(Releases, AppVersion, timeout.Token, IncludePreviews);
                    if (cancellation.IsCancellationRequested) return;
                    if (release is { IsNewer: true })
                    {
                        dialog.Title = L.Format($"发现新版本 {release.Tag}");
                        statusText.Text = L.Format($"可用版本：{release.Tag}");
                        if (release.InstallerSize > 0) statusText.Text += $"   ·   Windows x64   ·   {release.InstallerSize / 1048576d:0.0} MiB";
                        var displayNotes = await Task.Run(release.GetDisplayNotes, timeout.Token);
                        if (cancellation.IsCancellationRequested) return;
                        notes.Text = displayNotes;
                        details.Visibility = notes.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                        releaseLink.NavigateUri = release.Page; releaseLink.Visibility = Visibility.Visible;
                        downloadNext = release.CanDownload;
                        dialog.PrimaryButtonText = release.CanDownload ? L.Text("下载安装包") : "";
                        if (!release.CanDownload) statusText.Text += "\n" + L.Text("未找到可校验的 Windows x64 安装包，请打开发布页查看可用文件。");
                    }
                    else statusText.Text = release == null ? L.Text("此通道暂无可用版本。") : L.Text("已是最新版本。");
                }
            }
            catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
            {
                if (cancellation.IsCancellationRequested) return;
                statusText.Text = L.Text("GitHub 暂时限制了此网络的请求。请稍后再试，或打开发布页。");
                releaseLink.NavigateUri = release?.Page ?? new Uri($"https://github.com/{PublishedRelease.Repository}/releases");
                releaseLink.Visibility = Visibility.Visible;
                dialog.PrimaryButtonText = L.Text("重试");
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Xml.XmlException)
            {
                if (cancellation.IsCancellationRequested) return;
                // A replaced or removed release may have a new digest, size or asset name.
                // Fetch fresh metadata in that case. Retry network failures on the same version.
                if (download && e is InvalidDataException or HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
                    downloadNext = false;
                string reason = e switch
                {
                    OperationCanceledException => L.Text("连接超时，请检查网络后重试。"),
                    HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } when download => L.Text("下载中断，安装包不完整。"),
                    _ => e.Message
                };
                statusText.Text = (download ? L.Text("下载安装包失败。") : L.Text("无法从 GitHub 检查更新。")) + "\n" + reason;
                releaseLink.NavigateUri = release?.Page ?? new Uri($"https://github.com/{PublishedRelease.Repository}/releases");
                releaseLink.Visibility = Visibility.Visible;
                dialog.PrimaryButtonText = !downloadNext ? L.Text("重新检查") :
                    transfer.ResumeBytes > 0 ? L.Text("继续下载") : L.Text("重新下载");
            }
            finally
            {
                if (!cancellation.IsCancellationRequested)
                {
                    ring.IsActive = false; ring.Visibility = progress.Visibility = Visibility.Collapsed;
                    statusRow.ColumnSpacing = 0;
                    dialog.IsPrimaryButtonEnabled = true; dialog.CloseButtonText = L.Text("关闭");
                }
            }
        }
        Task operation = Task.CompletedTask;
        dialog.Opened += (_, _) => operation = LoadAsync(false);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (verified != null) { launchInstaller = true; return; }
            args.Cancel = true;
            operation = LoadAsync(downloadNext);
        };
        dialog.Closing += (_, _) => cancellation.Cancel();
        void OnClosed(object sender, WindowEventArgs args)
        {
            lifetime.Cancel();
            if (!cancellation.IsCancellationRequested) dialog.Hide();
            cancellation.Cancel();
        }
        checkingForUpdates = true;
        Closed += OnClosed;
        try
        {
            await dialog.ShowAsync();
            if (launchInstaller && verified != null)
            {
                try
                {
                    await using var locked = await transfer.LockVerifiedAsync(verified, lifetime.Token);
                    await Task.Run(() => UpdateBackup.Create(ClientSettings.Folder, backup));
                    await Settings.ExportProfileAsync(Path.Combine(backup, "profile.json"));
                    lifetime.Token.ThrowIfCancellationRequested();
                    using var installer = Process.Start(new ProcessStartInfo(verified) { UseShellExecute = true });
                    handedOff = true;
                    if (installer != null)
                    {
                        await installer.WaitForExitAsync(lifetime.Token);
                        handedOff = false;
                        if (installer.ExitCode is not (0 or 3010 or 1641) && frame.XamlRoot != null)
                        {
                            var hint = L.Text("可找回缺失的配置、工作区和草稿。已有文件不会被覆盖。备份目录") + "\n" + backup;
                            if (await DialogAsync(L.Text("安装未完成"), hint, L.Text("恢复缺失文件")))
                            {
                                int restored = await Task.Run(() => UpdateBackup.RestoreMissing(backup, ClientSettings.Folder));
                                await NoticeAsync(L.Text("恢复完成"), L.Format($"已恢复 {restored} 个文件，重启后生效。"));
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
                {
                    if (!lifetime.IsCancellationRequested)
                        await NoticeAsync(handedOff ? L.Text("安装未完成") : L.Text("未能启动更新，请重新检查更新。"), ex.Message);
                }
            }
        }
        finally
        {
            Closed -= OnClosed; cancellation.Cancel();
            try { await operation; }
            finally
            {
                checkingForUpdates = false;
                if (!handedOff && downloadFolder != null)
                {
                    try
                    {
                        transfer.Dispose();
                        if (verified != null) File.Delete(verified);
                        downloadFolder.Delete();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // A transient lock on the private temp folder must not break dialog cancellation.
                        Debug.WriteLine(e.Message);
                    }
                }
            }
        }
    }
}
