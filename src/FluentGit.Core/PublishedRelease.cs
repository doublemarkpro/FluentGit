using System.Net;
using System.Text.Json;
using NuGet.Versioning;

namespace FluentGit.Core;

public sealed record PublishedRelease(string Tag, bool IsNewer, Uri Page)
{
    public const string Repository = "doublemarkpro/FluentGit";
    public static async Task<PublishedRelease?> LatestAsync(HttpClient client, string installed, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("FluentGit/" + installed.Split('+')[0]);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            // GitHub's public latest-release redirect also works when the anonymous API quota is exhausted.
            using var latest = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{Repository}/releases/latest");
            using var page = await client.SendAsync(latest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (page.StatusCode == HttpStatusCode.NotFound) return null;
            page.EnsureSuccessStatusCode();
            var uri = page.RequestMessage?.RequestUri;
            var prefix = $"/{Repository}/releases/tag/";
            if (uri?.Scheme != "https" || uri.Host != "github.com" || !uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
            return Compare(Uri.UnescapeDataString(uri.AbsolutePath[prefix.Length..]), installed);
        }
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!json.RootElement.TryGetProperty("tag_name", out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { Length: > 0 } tag)
            throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
        return Compare(tag, installed);
    }

    private static PublishedRelease Compare(string tag, string installed)
    {
        if (!NuGetVersion.TryParse(tag.TrimStart('v', 'V'), out var remote))
            throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
        var local = NuGetVersion.Parse(installed);
        return new(tag, VersionComparer.VersionRelease.Compare(remote, local) > 0,
            new Uri($"https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}"));
    }
}