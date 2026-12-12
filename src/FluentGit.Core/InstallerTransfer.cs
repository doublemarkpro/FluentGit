using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace FluentGit.Core;

/// <summary>A single update dialog owns this transfer. A retry may reuse interrupted
/// bytes, but cannot reuse a prefix from another release or digest.</summary>
public sealed class InstallerTransfer : IDisposable
{
    private string? partial;
    private string? expected;
    private string? target;
    private long size;
    public long ResumeBytes { get; private set; }

    public void Dispose()
    {
        ResumeBytes = 0;
        if (partial != null) File.Delete(partial);
        partial = null;
        expected = target = null;
    }

    private static InvalidDataException SizeMismatch() =>
        new(L.Text("安装包大小与发布信息不符，请重新检查更新。"));

    private static async Task VerifyAsync(Stream stream, string digest, CancellationToken token)
    {
        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        if (!Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.Text("安装包 SHA256 校验失败。"));
    }

    // The user can leave the confirmation open indefinitely. Recheck the file
    // under a read lock and hold that lock until the OS opens the installer.
    public async Task<FileStream> LockVerifiedAsync(string path, CancellationToken token)
    {
        if (target != path || expected == null || partial != null) throw new InvalidOperationException();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        try
        {
            if (stream.Length != size) throw SizeMismatch();
            await VerifyAsync(stream, expected, token).ConfigureAwait(false);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal async Task<string> TransferAsync(HttpClient client, string url, string path, string digest, long advertisedSize,
        IProgress<int>? progress, CancellationToken token)
    {
        if (path != target || !digest.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
            advertisedSize > 0 && size != advertisedSize) Dispose();
        if (partial == null)
        {
            expected = digest;
            target = path;
            size = advertisedSize;
        }
        bool keep = false;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        try
        {
            long offset = ResumeBytes;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            idle.CancelAfter(timeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = headers.ContentRange;
                if (offset == 0 || range?.Unit != "bytes" || range.From != offset ||
                    range.Length is not long full || full <= offset || range.To != full - 1 ||
                    size > 0 && size != full) throw SizeMismatch();
                size = full;
            }
            else if (response.StatusCode == HttpStatusCode.OK && headers.ContentRange == null)
            {
                // Some CDNs ignore Range. Never append a complete response.
                offset = 0;
            }
            else throw SizeMismatch();
            if (headers.ContentLength is long declared)
            {
                if (declared == 0 || size > 0 && declared != size - offset) throw SizeMismatch();
                size = declared + offset;
            }
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (size > 0 && root is { Length: 3 } && new DriveInfo(root).AvailableFreeSpace < size - ResumeBytes)
                throw new IOException(L.Text("临时目录可用空间不足，请释放空间后重试。"));

            await using var source = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            var temp = partial ?? Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
            await using (var output = new FileStream(temp, partial == null ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, FileShare.None, 81920, true))
            {
                partial = temp;
                if (offset > 0 && output.Length != offset) throw SizeMismatch();
                output.SetLength(offset);
                output.Position = ResumeBytes = offset;
                var buffer = new byte[81920];
                int last = -1;
                while (true)
                {
                    idle.CancelAfter(timeout);
                    int n = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    if (size > 0 && n > size - ResumeBytes) throw SizeMismatch();
                    await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                    ResumeBytes += n;
                    var percent = size > 0 ? (int)Math.Min(99, ResumeBytes * 100d / size) : -1;
                    if (percent != last) { progress?.Report(percent); last = percent; }
                }
                if (ResumeBytes == 0 || size > 0 && size != ResumeBytes)
                    throw new EndOfStreamException(L.Text("下载中断，安装包不完整。"));
                size = ResumeBytes;
                await VerifyAsync(output, digest, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
            partial = null;
            ResumeBytes = 0;
            keep = true;
            progress?.Report(100);
            return path;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or HttpRequestException { StatusCode: null })
        {
            keep = !token.IsCancellationRequested && ResumeBytes > 0 && (size == 0 || ResumeBytes < size);
            throw;
        }
        finally { if (!keep) Dispose(); }
    }
}
