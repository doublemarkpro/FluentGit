using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using NuGet.Versioning;

namespace FluentGit.Core;

public sealed record PublishedRelease(string Tag, bool IsNewer, Uri Page)
{
    public const string Repository = "doublemarkpro/FluentGit";
    public string Notes { get; private init; } = "";
    public bool NotesAreHtml { get; private init; }
    public string? InstallerName { get; private init; }
    public long InstallerSize { get; private init; }
    private string? Digest { get; init; }
    private bool HasChecksum { get; init; }
    public bool CanDownload => InstallerName != null && (Digest != null || HasChecksum);
    public string GetDisplayNotes() => ReleaseNotes.ToPlainText(Notes, NotesAreHtml);

    public static async Task<PublishedRelease?> LatestAsync(HttpClient client, string installed, CancellationToken cancellationToken = default, bool previews = false)
    {
        if (previews)
        {
            PublishedRelease? best = null;
            NuGetVersion? highest = null;
            for (int pageNumber = 1; ; pageNumber++)
            {
                using var list = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=100&page={pageNumber}");
                list.Headers.UserAgent.ParseAdd("FluentGit/" + installed.Split('+')[0]);
                using var reply = await client.SendAsync(list, cancellationToken);
                if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    var recent = await LatestFromFeedAsync(client, installed, cancellationToken).ConfigureAwait(false);
                    if (recent == null) return best;
                    var feedVersion = NuGetVersion.Parse(recent.Tag.TrimStart('v', 'V'));
                    return highest == null || VersionComparer.VersionRelease.Compare(feedVersion, highest) > 0 ? recent : best;
                }
                reply.EnsureSuccessStatusCode();
                using var data = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(cancellationToken));
                if (data.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
                foreach (var row in data.RootElement.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || row.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                    if (!row.TryGetProperty("tag_name", out var name) || name.ValueKind != JsonValueKind.String ||
                        !NuGetVersion.TryParse(name.GetString()!.TrimStart('v','V'), out var version)) continue;
                    if (highest != null && VersionComparer.VersionRelease.Compare(version, highest) <= 0) continue;
                    best = FromJson(row, installed); highest = version;
                }
                if (!reply.Headers.TryGetValues("Link", out var links) || !links.Any(s => s.Contains("rel=\"next\"", StringComparison.Ordinal))) return best;
            }
        }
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
            var stable = Compare(Uri.UnescapeDataString(uri.AbsolutePath[prefix.Length..]), installed);
            return await WithVerifiedInstallerAsync(client, stable, cancellationToken).ConfigureAwait(false);
        }
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return FromJson(json.RootElement, installed);
    }

    private static async Task<PublishedRelease?> LatestFromFeedAsync(HttpClient client, string installed, CancellationToken token)
    {
        using var response = await client.GetAsync($"https://github.com/{Repository}/releases.atom", token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 4_000_000 });
        var feed = await XDocument.LoadAsync(reader, LoadOptions.None, token).ConfigureAwait(false);
        XNamespace atom = "http://www.w3.org/2005/Atom";
        if (feed.Root?.Name != atom + "feed") throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
        var prefix = $"https://github.com/{Repository}/releases/tag/";
        PublishedRelease? latest = null;
        NuGetVersion? highest = null;
        foreach (var entry in feed.Root.Elements(atom + "entry"))
        {
            var link = entry.Elements(atom + "link").FirstOrDefault(l => (string?)l.Attribute("rel") == "alternate");
            var href = (string?)link?.Attribute("href");
            if (href?.StartsWith(prefix, StringComparison.Ordinal) != true) continue;
            string tag = Uri.UnescapeDataString(href[prefix.Length..]);
            if (!NuGetVersion.TryParse(tag.TrimStart('v', 'V'), out var version) ||
                highest != null && VersionComparer.VersionRelease.Compare(version, highest) <= 0) continue;
            highest = version;
            var notes = entry.Element(atom + "content");
            latest = Compare(tag, installed) with { Notes = notes?.Value.Trim() ?? "", NotesAreHtml = (string?)notes?.Attribute("type") == "html" };
        }
        if (latest == null && feed.Root.Elements(atom + "entry").Any())
            throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
        return latest == null ? null : await WithVerifiedInstallerAsync(client, latest, token).ConfigureAwait(false);
    }

    // Both public fallbacks identify the release without returning its assets.
    private static async Task<PublishedRelease> WithVerifiedInstallerAsync(HttpClient client, PublishedRelease latest, CancellationToken token)
    {
        if (!latest.IsNewer) return latest;
        foreach (string extension in new[] { "exe", "msi" })
        {
            string name = InstallerFileName(latest.Tag, extension);
            string url = latest.DownloadUrl(name);
            using var manifest = new HttpRequestMessage(HttpMethod.Head, url + ".sha256");
            using var checksum = await client.SendAsync(manifest, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!checksum.IsSuccessStatusCode) continue;
            using var package = new HttpRequestMessage(HttpMethod.Head, url);
            using var asset = await client.SendAsync(package, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (asset.IsSuccessStatusCode)
                return latest with { InstallerName = name, HasChecksum = true, InstallerSize = asset.Content.Headers.ContentLength ?? 0 };
        }
        return latest;
    }

    private static string InstallerFileName(string tag, string extension) => $"FluentGit-{tag.TrimStart('v', 'V')}-win-x64-setup.{extension}";
    private string DownloadUrl(string name) => $"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(Tag)}/{Uri.EscapeDataString(name)}";

    private static PublishedRelease FromJson(JsonElement row, string installed)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("tag_name", out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { Length: > 0 } tag)
            throw new InvalidDataException(L.Text("无法识别 GitHub 发布标签中的版本号。"));
        var release = Compare(tag, installed) with { Notes = row.TryGetProperty("body", out var notes) && notes.ValueKind == JsonValueKind.String ? notes.GetString()!.Trim() : "" };
        if (!row.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return release;
        var matches = assets.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String).ToArray();
        foreach (var extension in new[] { "exe", "msi" })
        {
            string file = InstallerFileName(tag, extension);
            var asset = matches.FirstOrDefault(a => a.GetProperty("name").GetString() == file);
            if (asset.ValueKind == JsonValueKind.Undefined) continue;
            var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            return release with { InstallerName = file, InstallerSize = asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) ? bytes : 0,
                Digest = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true && ValidHash(digest[7..]) ? digest[7..] : null,
                HasChecksum = matches.Any(a => a.GetProperty("name").GetString() == file + ".sha256") };
        }
        return release;
    }

    private static bool ValidHash(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit);

    public async Task<string> DownloadAsync(HttpClient client, string directory, IProgress<int>? progress, CancellationToken token)
    {
        if (!IsNewer || !CanDownload) throw new InvalidOperationException();
        string name = InstallerName!;
        var url = DownloadUrl(name);
        // The overall transfer may take several minutes. Do not leave a stalled
        // network read spinning until the full download budget has elapsed.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var networkTimeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(networkTimeout);
        string? expected = Digest;
        if (expected == null)
        {
            using var sidecar = await client.GetAsync(url + ".sha256", HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            sidecar.EnsureSuccessStatusCode();
            await sidecar.Content.LoadIntoBufferAsync(16384, idle.Token).ConfigureAwait(false);
            var manifest = await sidecar.Content.ReadAsStringAsync(idle.Token).ConfigureAwait(false);
            var fields = manifest.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 2 || !ValidHash(fields[0]) || fields[1] != name && fields[1] != "*" + name)
                throw new InvalidDataException(L.Text("安装包 SHA256 校验失败。"));
            expected = fields[0];
        }
        idle.CancelAfter(networkTimeout);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? declared = response.Content.Headers.ContentLength;
        if (response.StatusCode == HttpStatusCode.PartialContent || declared == 0 ||
            InstallerSize > 0 && declared.HasValue && declared != InstallerSize)
            throw new InvalidDataException(L.Text("安装包大小与发布信息不符，请重新检查更新。"));
        var path = Path.Combine(directory, name);
        var partial = Path.Combine(directory, Path.GetRandomFileName());
        bool writing = false;
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length = InstallerSize > 0 ? InstallerSize : declared ?? 0;
            long total = 0;
            int last = -1;
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                writing = true;
                var buffer = new byte[81920];
                while (true)
                {
                    idle.CancelAfter(networkTimeout);
                    int n = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    if (length > 0 && total + n > length)
                        throw new InvalidDataException(L.Text("安装包大小与发布信息不符，请重新检查更新。"));
                    await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, n); total += n;
                    var percent = length > 0 ? (int)Math.Min(99, total * 100d / length) : -1;
                    if (percent != last) { progress?.Report(percent); last = percent; }
                }
            }
            if (total == 0 || length > 0 && length != total)
                throw new EndOfStreamException(L.Text("下载中断，安装包不完整。"));
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.Text("安装包 SHA256 校验失败。"));
            token.ThrowIfCancellationRequested();
            File.Move(partial, path, true);
            writing = false;
            progress?.Report(100);
            return path;
        }
        finally { if (writing) File.Delete(partial); }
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
