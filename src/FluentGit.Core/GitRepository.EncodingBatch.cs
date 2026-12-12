using System.Text;
using System.Security.Cryptography;

namespace FluentGit.Core;

public sealed record EncodingChange(string Path, string Source, string Target, long Before, long After,
    string Preview, string OriginalHash, string OutputHash);

public sealed class EncodingBatch
{
    internal GitRepository Owner { get; }
    public IReadOnlyList<EncodingChange> Files { get; }
    internal EncodingBatch(GitRepository repo, List<EncodingChange> files) => (Owner, Files) = (repo, files.AsReadOnly());
}

public sealed partial class GitRepository
{
    private static string ConversionHash(byte[] raw) => Convert.ToHexString(SHA256.HashData(raw));

    private string ConversionFile(string path)
    {
        var file = RegularWorkTreeFile(path, allowMissing: false);
        if (Path.GetFileName(path).Equals(".gitattributes", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("请通过文件属性编辑 .gitattributes。"));
        for (string? dir = Path.GetDirectoryName(file); dir != null &&
             !dir.Equals(Path.TrimEndingDirectorySeparator(Root), StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir))
            if (Path.Exists(Path.Combine(dir, ".git"))) throw new IOException(L.Format($"文件属于其他仓库：{path}"));
        return file;
    }

    private async Task ValidateConversionsAsync(string[] paths, string target, CancellationToken token)
    {
        var attributes = await WorkingEncodingsAsync(string.Join('\0', paths) + '\0', null, token).ConfigureAwait(false);
        var conflicts = (await StatusAsync(token).ConfigureAwait(false)).Files.Where(x => x.Conflict)
            .Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (conflicts.Contains(path)) throw new InvalidOperationException(L.Format($"请先解决文件冲突：{path}"));
            var declared = attributes[path];
            if (declared is not ("UNSPECIFIED" or "UNSET") && declared != target && !(target == "GBK" && declared == "CP936"))
                throw new InvalidOperationException(L.Format($"{path} 的属性指定 {declared}，请先核对文件属性。"));
        }
    }

    private static byte[] Transcode(string path, byte[] bytes, string source, string destination, out string text)
    {
        static Encoding Codec(string name) => name switch
        {
            "UTF-8" => SourceEncodingTools.Utf8Strict,
            "GBK" or "GB2312" => SourceEncodingTools.Gbk,
            _ => throw new ArgumentException(L.Text("无效的编码。"))
        };
        if (bytes.Contains((byte)0)) throw new InvalidDataException(L.Format($"跳过二进制文件：{path}"));
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        if (bom && source != "UTF-8") throw new InvalidDataException(L.Format($"该文件具有 UTF-8 签名：{path}"));
        // A UTF-8 Chinese string can also round-trip through CP936 as garbled text. Do not silently
        // transcode it in a mixed batch, especially when non-ASCII text starts beyond the preview.
        if (source != "UTF-8" && bytes.Any(b => b > 127))
        {
            try
            {
                SourceEncodingTools.Utf8Strict.GetCharCount(bytes);
                throw new InvalidOperationException(L.Format($"文件可能已是 UTF-8，请缩小范围或单独设置：{path}"));
            }
            catch (DecoderFallbackException) { }
        }
        try
        {
            var input = bytes.AsSpan(bom ? 3 : 0);
            var decoder = Codec(source);
            text = decoder.GetString(input);
            var encoder = Codec(destination);
            var output = encoder.GetBytes(text);
            if (!input.SequenceEqual(decoder.GetBytes(text)) || encoder.GetString(output) != text)
                throw new InvalidDataException(L.Format($"该文件无法无损转换：{path}"));
            return output;
        }
        catch (Exception ex) when (ex is EncoderFallbackException or DecoderFallbackException)
        { throw new InvalidDataException(L.Format($"该文件无法无损转换：{path}"), ex); }
    }

    public async Task<EncodingBatch> ReviewConversionsAsync(IEnumerable<string> files, string source, string destination,
        CancellationToken token = default)
    {
        if (source == destination) throw new ArgumentException(L.Text("请选择不同的源编码与目标编码。"));
        var paths = files.Select(p => Path.IsPathFullyQualified(p) ? Path.GetRelativePath(Root, p) : p)
            .Select(p => p.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length is 0 or > 100) throw new ArgumentException(L.Text("请选择当前仓库中的 1 到 100 个文件。"));
        foreach (string path in paths) ConversionFile(path);
        await ValidateConversionsAsync(paths, destination, token).ConfigureAwait(false);
        var changes = new List<EncodingChange>();
        var scratch = Directory.CreateTempSubdirectory("FluentGit-convert-");
        var legacy = new List<(string, string)>();
        try
        {
            long total = 0;
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                var file = ConversionFile(path);
                await using var input = OpenDiscardFile(file);
                if (input.Length > 8 * 1024 * 1024 || (total += input.Length) > 64 * 1024 * 1024)
                    throw new InvalidDataException(L.Text("每个文件最多 8 MB，每批最多 64 MB。"));
                var bytes = new byte[input.Length];
                await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                var output = Transcode(path, bytes, source, destination, out var text);
                // Windows CP936 includes characters outside GB2312. Verify the narrower set with Git.
                if (source == "GB2312" || destination == "GB2312")
                {
                    var candidate = Path.Combine(scratch.FullName, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
                    await File.WriteAllBytesAsync(candidate, source == "GB2312" ? bytes : output, token).ConfigureAwait(false);
                    legacy.Add((path, "GB2312"));
                }
                changes.Add(new(path, source, destination, bytes.Length, output.Length, text.Length <= 4096 ? text :
                    text[..4096] + "\n" + L.Text("仅显示前 4096 个字符。"), ConversionHash(bytes), ConversionHash(output)));
            }
            if (legacy.Count > 0)
                await VerifyLegacyFilesAsync(scratch.FullName, legacy, token, scratch.FullName).ConfigureAwait(false);
            return new(this, changes);
        }
        finally { scratch.Delete(true); }
    }

    public Task ApplyConversionsAsync(EncodingBatch plan, CancellationToken token = default) =>
        WriteAsync(async () =>
        {
            if (plan.Owner != this) throw new InvalidOperationException(L.Text("请重新预览转换结果。"));
            var targets = plan.Files.Where(f => f.OriginalHash != f.OutputHash).ToArray();
            if (targets.Length == 0) return;
            var folder = Directory.CreateDirectory(DiscardFolder);
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(L.Text("不能将恢复副本保存到链接目录。"));
            var pending = Directory.CreateDirectory(Path.Combine(DiscardFolder, ".pending-" + NewDiscardId()));
            var locked = new List<(FileStream Handle, string Work, string Temporary, string Backup)>();
            int applied = 0;
            try
            {
                foreach (var entry in targets)
                {
                    token.ThrowIfCancellationRequested();
                    var file = ConversionFile(entry.Path);
                    var temporary = Path.Combine(pending.FullName, locked.Count + ".tmp");
                    var backup = Path.Combine(DiscardFolder, NewDiscardId(), entry.Path);
                    var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                        65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    locked.Add((reader, file, temporary, backup));
                    var bytes = new byte[entry.Before];
                    if (reader.Length != bytes.Length) throw RestoreChanged();
                    await reader.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    if (ConversionHash(bytes) != entry.OriginalHash) throw RestoreChanged();
                    var raw = Transcode(entry.Path, bytes, entry.Source, entry.Target, out _);
                    if (ConversionHash(raw) != entry.OutputHash) throw RestoreChanged();
                    await File.WriteAllBytesAsync(temporary, raw, token).ConfigureAwait(false);
                }
                await ValidateConversionsAsync(targets.Select(c => c.Path).ToArray(), targets[0].Target, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                // Finish each replacement atomically, keeping the displaced bytes in Discard history.
                for (; applied < locked.Count; applied++)
                {
                    var item = locked[applied];
                    var change = targets[applied];
                    await using var verify = OpenDiscardFile(ConversionFile(change.Path));
                    if (await FingerprintAsync(verify, CancellationToken.None).ConfigureAwait(false) != change.OriginalHash)
                        throw RestoreChanged();
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Backup)!);
                    File.Replace(item.Temporary, item.Work, item.Backup);
                }
            }
            catch (Exception ex) when (applied != 0)
            {
                throw new IOException(L.Format($"已转换 {applied} 个文件，原件见「丢弃记录」。其余未转换。") + "\n" + ex.Message, ex);
            }
            finally
            {
                foreach (var item in locked) await item.Handle.DisposeAsync().ConfigureAwait(false);
                pending.Delete(true);
            }
        }, token);
}
