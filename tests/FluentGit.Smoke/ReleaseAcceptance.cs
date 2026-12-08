using System.Net;
using FluentGit.Core;

internal static class ReleaseAcceptance
{
    private sealed class GitHubReply(HttpStatusCode status, string body, Uri? redirect = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head && request.RequestUri?.AbsoluteUri == "https://github.com/doublemarkpro/FluentGit/releases/latest")
                return Task.FromResult(new HttpResponseMessage(redirect == null ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
                    { RequestMessage = new HttpRequestMessage(HttpMethod.Head, redirect) });
            if (request.RequestUri?.AbsoluteUri != "https://api.github.com/repos/doublemarkpro/FluentGit/releases/latest" ||
                request.Headers.UserAgent.Count == 0) throw new Exception("Unexpected release request");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    internal static async Task RunAsync()
    {
        L.SetLanguage("en-US");
        try
        {
            if (L.Text("偏好设置") != "Preferences" || L.Format($"提交   {"用户的中文提交"}") != "Commit   用户的中文提交")
                throw new Exception("English catalog or interpolation failed.");
        }
        finally { L.SetLanguage("zh-CN"); }
        if (L.Text("偏好设置") != "偏好设置") throw new Exception("Chinese fallback failed.");

        foreach (var (tag, local, newer) in new[] {
            ("v1.1.0", "1.1.1-preview.4", false), ("v1.1.1", "1.1.1-preview.4", true),
            ("v1.1.1", "1.1.1+abc", false), ("v1.2.0", "1.1.1", true), ("v1.1.2-preview.11", "1.1.2-preview.9", true) })
        {
            using var client = new HttpClient(new GitHubReply(HttpStatusCode.OK, $$"""{"tag_name":"{{tag}}"}"""));
            var release = await PublishedRelease.LatestAsync(client, local);
            if (release?.IsNewer != newer || release.Page.AbsoluteUri != $"https://github.com/doublemarkpro/FluentGit/releases/tag/{tag}")
                throw new Exception($"Release comparison failed for {tag} / {local}.");
        }
        using var empty = new HttpClient(new GitHubReply(HttpStatusCode.NotFound, "{}"));
        if (await PublishedRelease.LatestAsync(empty, "1.0.0") != null) throw new Exception("Expected no stable release.");
        using var invalid = new HttpClient(new GitHubReply(HttpStatusCode.OK, """{"tag_name":"nightly"}"""));
        try { await PublishedRelease.LatestAsync(invalid, "1.0.0"); throw new Exception("Invalid tag accepted."); }
        catch (InvalidDataException) { }
        using var fallback = new HttpClient(new GitHubReply(HttpStatusCode.TooManyRequests, "", new Uri("https://github.com/doublemarkpro/FluentGit/releases/tag/v2.0.0")));
        if ((await PublishedRelease.LatestAsync(fallback, "1.1.1"))?.IsNewer != true) throw new Exception("Public release fallback failed.");
        using var limited = new HttpClient(new GitHubReply(HttpStatusCode.Forbidden, "{}"));
        try { await PublishedRelease.LatestAsync(limited, "1.0.0"); throw new Exception("HTTP error ignored."); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Forbidden) { }
        Console.WriteLine("PASS language catalog, preserved user text and GitHub release status/version comparisons");
    }
}