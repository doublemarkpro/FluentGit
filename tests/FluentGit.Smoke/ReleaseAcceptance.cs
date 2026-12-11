using System.Net;
using FluentGit.Core;

internal static class ReleaseAcceptance
{
    private sealed class AssetFeed(bool corrupt, bool sidecar, HttpStatusCode? limited = null) : HttpMessageHandler
    {
        internal const string Name = "FluentGit-2.0.0-preview.3-win-x64-setup.exe";
        internal static readonly byte[] Payload = "FluentGit update test"u8.ToArray();
        private static readonly string Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Payload));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            const string download = $"https://github.com/doublemarkpro/FluentGit/releases/download/v2.0.0-preview.3/{Name}";
            HttpContent content;
            if (url == download + ".sha256") content = new StringContent($"{Hash}  {Name}\n");
            else if (url == download) content = new ByteArrayContent(corrupt ? new byte[Payload.Length] : Payload);
            else if (url == "https://github.com/doublemarkpro/FluentGit/releases.atom" && limited != null)
                content = new StringContent("""
                    <feed xmlns="http://www.w3.org/2005/Atom">
                      <entry><link rel="alternate" href="https://github.com/doublemarkpro/FluentGit/releases/tag/v1.0.0"/></entry>
                      <entry><link rel="alternate" href="https://github.com/example/foreign/releases/tag/v9.0.0"/></entry>
                      <entry><link rel="alternate" href="https://github.com/doublemarkpro/FluentGit/releases/tag/v2.0.0-preview.3"/>
                        <content type="html"><![CDATA[<p>Release &amp; notes</p><ul><li>修复 <code>diff</code></li><li>更新</li></ul><style>.hidden{}</style>]]></content></entry>
                    </feed>
                    """);
            else if (url == "https://api.github.com/repos/doublemarkpro/FluentGit/releases?per_page=100&page=1")
            {
                if (limited.HasValue) return Task.FromResult(new HttpResponseMessage(limited.Value));
                var rows = new object[] {
                    new { tag_name = "v8.0.0", draft = true }, new { tag_name = "nightly" },
                    new { tag_name = "v2.0.0-preview.3", body = "**Release notes**", assets = new object[] {
                        new { name = Name, size = Payload.Length, digest = sidecar ? null : "sha256:" + Hash },
                        new { name = Name + ".sha256" }, new { name = Name.Replace(".exe",".msi") } } },
                    new { tag_name = "v1.0.0" } };
                content = new StringContent(System.Text.Json.JsonSerializer.Serialize(rows));
            }
            else throw new Exception("Unexpected release asset URL: " + url);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static async Task CheckDownloadsAsync()
    {
        var directory = Directory.CreateTempSubdirectory("fluentgit-download-test-");
        try
        {
            foreach (var (sidecar, limited) in new (bool, HttpStatusCode?)[] {
                (true, null), (false, null), (true, HttpStatusCode.Forbidden), (true, HttpStatusCode.TooManyRequests) })
            foreach (bool corrupt in new[] { true, false })
            {
                using var client = new HttpClient(new AssetFeed(corrupt, sidecar, limited));
                var release = await PublishedRelease.LatestAsync(client, "1.2.0", previews: true);
                if (release is not { CanDownload: true, IsNewer: true, InstallerName: AssetFeed.Name })
                    throw new Exception("Wrong prerelease or setup asset selected");
                var expectedNotes = limited.HasValue ? "Release & notes\n• 修复 diff\n• 更新" : "Release notes";
                if (release.GetDisplayNotes().ReplaceLineEndings("\n") != expectedNotes)
                    throw new Exception("Update dialog did not receive readable release notes");
                try
                {
                    var file = await release.DownloadAsync(client, directory.FullName, null, default);
                    if (corrupt || !(await File.ReadAllBytesAsync(file)).SequenceEqual(AssetFeed.Payload))
                        throw new Exception("Incorrect release payload accepted");
                    File.Delete(file);
                }
                catch (InvalidDataException) when (corrupt) { }
                if (directory.GetFiles().Length != 0) throw new Exception("Update left partial download");
            }
        }
        finally { directory.Delete(); }
        Console.WriteLine("PASS prerelease selection, 403/429 Atom fallback, setup assets, SHA256 digest and manifest, rejection and cleanup of damaged downloads");
    }

    private sealed class GitHubReply(HttpStatusCode status, string body, Uri? redirect = null, bool manifest = true, bool corrupt = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string stableName = "FluentGit-2.0.0-win-x64-setup.exe";
            const string setup = "https://github.com/doublemarkpro/FluentGit/releases/download/v2.0.0/" + stableName;
            string url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith(setup[..^3], StringComparison.Ordinal))
            {
                if (url == setup)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(corrupt ? new byte[AssetFeed.Payload.Length] : AssetFeed.Payload) });
                if (url == setup + ".sha256" && manifest)
                {
                    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(AssetFeed.Payload));
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{hash}  {stableName}\n") });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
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
        var redirect = new Uri("https://github.com/doublemarkpro/FluentGit/releases/tag/v2.0.0");
        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests })
        {
            using var missing = new HttpClient(new GitHubReply(status, "", redirect, manifest: false));
            if (await PublishedRelease.LatestAsync(missing, "1.1.1") is not { IsNewer: true, CanDownload: false })
                throw new Exception("Missing stable checksum was accepted");
            foreach (bool corrupt in new[] { false, true })
            {
                using var fallback = new HttpClient(new GitHubReply(status, "", redirect, corrupt: corrupt));
                var stable = await PublishedRelease.LatestAsync(fallback, "1.1.1");
                if (stable is not { Tag: "v2.0.0", CanDownload: true, IsNewer: true }) throw new Exception("No stable download after rate limiting");
                var temp = Directory.CreateTempSubdirectory("fluentgit-stable-test-");
                try
                {
                    var file = await stable.DownloadAsync(fallback, temp.FullName, null, default);
                    if (corrupt || !File.ReadAllBytes(file).SequenceEqual(AssetFeed.Payload)) throw new Exception("Incorrect stable payload");
                }
                catch (InvalidDataException) when (corrupt) { }
                finally { temp.Delete(true); }
            }
        }
        Console.WriteLine("PASS stable channel 403/429 fallback, verified installer and missing/damaged asset handling");
        using var limited = new HttpClient(new GitHubReply(HttpStatusCode.Forbidden, "{}"));
        try { await PublishedRelease.LatestAsync(limited, "1.0.0"); throw new Exception("HTTP error ignored."); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Forbidden) { }
        await CheckDownloadsAsync();
        Console.WriteLine("PASS language catalog, preserved user text and GitHub release status/version comparisons");
    }
}
