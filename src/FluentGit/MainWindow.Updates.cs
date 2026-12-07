using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private static readonly HttpClient Releases = new() { Timeout = TimeSpan.FromSeconds(20) };

    private async Task CheckForUpdatesAsync()
    {
        var local = typeof(MainWindow).Assembly.GetName().Version!;
        var version = new Version(local.Major, local.Minor, local.Build);
        var slug = await PromptAsync($"检查更新 · FluentGit {version}", "FluentGit 的 GitHub 发布仓库（所有者/仓库名）", "查询", Settings.ReleaseRepository);
        if (slug is null) return;
        if (!Regex.IsMatch(slug, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") || slug.Split('/').Any(s => s is "." or ".."))
            throw new ArgumentException("请输入形如 organization/FluentGit 的仓库名。");
        Settings.ReleaseRepository = slug; Settings.Save();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{slug}/releases/latest");
        request.Headers.UserAgent.ParseAdd("FluentGit/" + version);
        using var response = await Releases.SendAsync(request);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await NoticeAsync("检查更新", $"{slug} 尚无可访问的稳定发布。"); return;
        }
        response.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (Version.TryParse(tag.TrimStart('v', 'V'), out var remote) && remote <= version)
        {
            await NoticeAsync("检查更新", $"当前版本 {version}，发布仓库最新版本 {tag}。"); return;
        }
        if (await DialogAsync("检查更新", $"当前版本 {version}\n{slug} 的最新发布为 {tag}。", "查看发布"))
            await Launcher.LaunchUriAsync(new Uri($"https://github.com/{slug}/releases/latest"));
    }
}
