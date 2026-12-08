using System.Net.Http;
using System.Reflection;
using FluentGit.Core;
using Windows.System;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private static readonly HttpClient Releases = new() { Timeout = TimeSpan.FromSeconds(20) };

    private async Task CheckForUpdatesAsync()
    {
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        PublishedRelease? release;
        try { release = await PublishedRelease.LatestAsync(Releases, version); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            await NoticeAsync(L.Text("检查更新"), L.Format($"无法从 GitHub 检查更新。请稍后重试。\n\n{e.Message}"));
            return;
        }
        if (release == null) { await NoticeAsync(L.Text("检查更新"), L.Text("GitHub 上暂无可访问的正式版本。")); return; }
        if (!release.IsNewer)
        {
            await NoticeAsync(L.Text("检查更新"), L.Format($"已是最新版本。\n\n已安装：{version}\nGitHub 最新正式版：{release.Tag}"));
            return;
        }
        if (await DialogAsync(L.Text("发现新版本"), L.Format($"已安装：{version}\n可用版本：{release.Tag}"), L.Text("查看发布并下载")))
            await Launcher.LaunchUriAsync(release.Page);
    }
}