using System.Net;
using FluentGit.Core;

internal static class ReleaseAcceptance
{
    private sealed class AssetFeed(bool corrupt, bool sidecar, HttpStatusCode? limited = null,
        Func<HttpResponseMessage>? firstDownload = null, string? checksum = null,
        Func<HttpRequestMessage,HttpResponseMessage>? retry = null) : HttpMessageHandler
    {
        internal const string Name = "FluentGit-2.0.0-preview.3-win-x64-setup.exe";
        internal static readonly byte[] Payload = "FluentGit update test"u8.ToArray();
        private static readonly string Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Payload));
        public int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            const string download = $"https://github.com/doublemarkpro/FluentGit/releases/download/v2.0.0-preview.3/{Name}";
            HttpContent content;
            if (url == download + ".sha256") content = new StringContent(checksum ?? $"{Hash}  {Name}\n");
            else if (url == download)
            {
                if (request.Method == HttpMethod.Get && ++Attempts == 1 && firstDownload != null)
                    return Task.FromResult(firstDownload());
                if (Attempts > 1 && retry != null) return Task.FromResult(retry(request));
                content = new ByteArrayContent(corrupt ? new byte[Payload.Length] : Payload);
            }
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

    private sealed class BrokenStream(bool eof) : MemoryStream(AssetFeed.Payload)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (Position == 0) return base.ReadAsync(buffer[..5], token);
            if (eof) return ValueTask.FromResult(0);
            throw new HttpIOException(HttpRequestError.ResponseEnded, "Connection closed mid-download");
        }
    }

    private sealed class Meter(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private static async Task CheckResumingAsync()
    {
        var folder = Directory.CreateTempSubdirectory("fluentgit-resume-test-");
        try
        {
            var bytes = AssetFeed.Payload;
            foreach (string scenario in new[] { "range", "restart", "offset", "total", "corrupt", "abandon" })
            {
                string path = Path.Combine(folder.FullName, AssetFeed.Name);
                File.WriteAllText(path, "previous");
                using var transfer = new InstallerTransfer();
                using var client = new HttpClient(new AssetFeed(false, true,
                    firstDownload: () => new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream(false)) },
                    retry: request =>
                    {
                        if (request.Headers.Range?.ToString() != "bytes=5-") throw new Exception("Missing byte range");
                        if (scenario == "restart") return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                        var content = new ByteArrayContent(scenario == "corrupt" ? new byte[bytes.Length - 5] : bytes[5..]);
                        content.Headers.ContentRange = new(scenario == "offset" ? 4 : 5, bytes.Length - 1,
                            bytes.Length + (scenario == "total" ? 1 : 0));
                        return new(HttpStatusCode.PartialContent) { Content = content };
                    }));
                var release = (await PublishedRelease.LatestAsync(client, "1.2.0", previews: true))!;
                try { await release.DownloadAsync(client, folder.FullName, null, default, transfer); throw new Exception("No interruption"); }
                catch (HttpIOException) { }
                if (transfer.ResumeBytes != 5 || File.ReadAllText(path) != "previous") throw new Exception("Lost partial or replaced installer");
                try
                {
                    if (scenario == "abandon") transfer.Dispose();
                    else
                    {
                        await release.DownloadAsync(client, folder.FullName, null, default, transfer);
                        if (scenario is not ("range" or "restart")) throw new Exception($"Accepted invalid {scenario}");
                        using (var locked = await transfer.LockVerifiedAsync(path, default))
                            if (locked.Length != bytes.Length) throw new Exception("Incorrect length");
                        File.WriteAllBytes(path, new byte[bytes.Length]);
                        try { using var file = await transfer.LockVerifiedAsync(path, default); throw new Exception("Tampered installer accepted"); }
                        catch (InvalidDataException) { }
                    }
                }
                catch (InvalidDataException) when (scenario is "offset" or "total" or "corrupt")
                {
                    if (File.ReadAllText(path) != "previous") throw new Exception("Invalid bytes published");
                }
                if (transfer.ResumeBytes != 0 || folder.GetFiles().Length != 1) throw new Exception("Leaked partial");
            }
            string root = folder.FullName, backup = Path.Combine(root, "backup");
            Directory.CreateDirectory(Path.Combine(root, "Easy"));
            Directory.CreateDirectory(Path.Combine(root, "drafts"));
            File.WriteAllText(Path.Combine(root, "Easy", "test.json"), "simple");
            File.WriteAllText(Path.Combine(root, "drafts", "test.json"), "professional");
            File.WriteAllText(Path.Combine(root, "preferences.json"), """{"Workspaces":{"QA":[]}}""");
            File.WriteAllText(Path.Combine(root, "custom-actions.json"), "excluded");
            UpdateBackup.Create(root, backup);
            File.WriteAllText(Path.Combine(root, "Easy", "test.json"), "new");
            File.Delete(Path.Combine(root, "drafts", "test.json"));
            File.Delete(Path.Combine(root, "preferences.json"));
            if (UpdateBackup.RestoreMissing(backup, root) != 2 || UpdateBackup.RestoreMissing(backup, root) != 0 ||
                !File.ReadAllText(Path.Combine(root, "preferences.json")).Contains("QA") ||
                File.ReadAllText(Path.Combine(root, "Easy", "test.json")) != "new" ||
                File.ReadAllText(Path.Combine(backup, "Easy", "test.json")) != "simple" ||
                File.ReadAllText(Path.Combine(root, "drafts", "test.json")) != "professional" ||
                File.Exists(Path.Combine(backup, "custom-actions.json"))) throw new Exception("Incorrect profile recovery");
        }
        finally { folder.Delete(true); }
        Console.WriteLine("PASS resume, ignored and malformed ranges, tamper detection, abandon and non-destructive workspace/draft recovery");
    }

    private static async Task CheckRecoveryAsync()
    {
        var folder = Directory.CreateTempSubdirectory("fluentgit-recovery-test-");
        try
        {
            var destination = Path.Combine(folder.FullName, AssetFeed.Name);
            foreach (string fault in new[] { "disconnect", "eof", "cancel", "partial", "length", "digest" })
            {
                var transport = new AssetFeed(false, true, firstDownload: () =>
                    new HttpResponseMessage(fault == "partial" ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                    {
                        Content = fault switch
                        {
                            "digest" => new ByteArrayContent(new byte[AssetFeed.Payload.Length]),
                            "length" => new ByteArrayContent(AssetFeed.Payload[..5]),
                            _ => new StreamContent(new BrokenStream(fault == "eof"))
                        }
                    });
                using var client = new HttpClient(transport);
                var release = await PublishedRelease.LatestAsync(client, "1.2.0", previews: true)
                    ?? throw new Exception("Missing recovery test release");
                File.WriteAllText(destination, "previous");
                using var cancel = new CancellationTokenSource();
                var readings = new List<int>();
                var meter = new Meter(percent =>
                {
                    readings.Add(percent);
                    if (fault == "cancel" && percent > 0) cancel.Cancel();
                });
                try
                {
                    await release.DownloadAsync(client, folder.FullName, meter, cancel.Token);
                    throw new Exception($"Accepted {fault} download");
                }
                catch (OperationCanceledException) when (fault == "cancel" && cancel.IsCancellationRequested) { }
                catch (HttpIOException) when (fault == "disconnect") { }
                catch (EndOfStreamException) when (fault == "eof") { }
                catch (InvalidDataException) when (fault is "partial" or "length" or "digest") { }
                if (folder.GetFiles().Length != 1 || File.ReadAllText(destination) != "previous" || readings.Contains(100))
                    throw new Exception($"Incomplete {fault} download persisted or reported success");
                if (fault is "disconnect" or "eof" or "cancel" && readings.Count == 0)
                    throw new Exception($"Fault {fault} was not injected during transfer");
                readings.Clear();
                var path = await release.DownloadAsync(client, folder.FullName, new Meter(readings.Add), default);
                if (transport.Attempts != 2 || path != destination || !File.ReadAllBytes(path).SequenceEqual(AssetFeed.Payload) ||
                    folder.GetFiles().Length != 1 || readings.LastOrDefault() != 100)
                    throw new Exception($"Failed clean retry following {fault}");
                File.Delete(path);
            }
            foreach (var checksum in new[] { "bad  " + AssetFeed.Name, new string('a', 64) + "  wrong.exe" })
            {
                var handler = new AssetFeed(false, true, checksum: checksum);
                using var client = new HttpClient(handler);
                var release = await PublishedRelease.LatestAsync(client, "1.2.0", previews: true);
                try
                {
                    await release!.DownloadAsync(client, folder.FullName, null, default);
                    throw new Exception("Accepted malformed or mismatched SHA256 sidecar");
                }
                catch (InvalidDataException) { }
                if (handler.Attempts != 0 || folder.GetFiles().Length != 0)
                    throw new Exception("Downloaded executable despite invalid sidecar");
            }
        }
        finally { folder.Delete(true); }
        Console.WriteLine("PASS update interruption, early EOF, cancellation, partial responses, size and checksum errors, cleanup and verified retry");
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
        await CheckRecoveryAsync();
        await CheckResumingAsync();
        Console.WriteLine("PASS language catalog, preserved user text and GitHub release status/version comparisons");
    }
}
