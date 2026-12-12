using System.Text;

namespace FluentGit.Core;

public sealed record GitConflictText(byte[] Original, string IndexEntries, string? MergeWithBase)
{
    public string EncodingName { get; init; } = "UTF-8";
    internal string? Attribute { get; init; }
    private Encoding Codec => SourceEncodingTools.Legacy(EncodingName) ? SourceEncodingTools.Gbk : SourceEncodingTools.Utf8Strict;
    public string Decode() => Codec.GetString(Original);
    public byte[] Encode(string text)
    {
        try { return Codec.GetBytes(text); }
        catch (EncoderFallbackException)
        {
            throw new InvalidOperationException(L.Format($"合并结果包含 {EncodingName} 无法保存的字符，请修改后重试。"));
        }
    }
}

public sealed partial class GitRepository
{
    public async Task<GitConflictText> ReadConflictTextAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = RegularWorkTreeFile(path, allowMissing: false);
        var entries = await ReadAsync(["ls-files", "-u", "-z", "--", path], cancellationToken).ConfigureAwait(false);
        if (entries.Length == 0) throw new InvalidOperationException(L.Text("此文件的冲突已被解决。"));
        var info = new FileInfo(fullPath);
        if (!info.Exists || info.Length > 4 * 1024 * 1024)
            throw new InvalidOperationException(L.Text("逐区块编辑支持 4 MB 以内的文本文件。此冲突可以按整个文件解决。"));
        var original = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        if (original.Contains((byte)0))
            throw new InvalidOperationException(L.Text("二进制冲突可以按整个文件解决。"));
        var attribute = (await WorkingEncodingsAsync(path + "\0", null, cancellationToken).ConfigureAwait(false))[path];
        var encoding = attribute is "UNSET" or "UNSPECIFIED"
            ? System.Text.Unicode.Utf8.IsValid(original) ? "UTF-8" : "GBK" : attribute;
        if (!SourceEncodingTools.Legacy(encoding) && encoding != "UTF-8")
            throw new InvalidOperationException(L.Text("无法无损读取此编码，请使用外部工具处理冲突。"));
        var file = new GitConflictText(original, entries, null) { EncodingName = encoding, Attribute = attribute };
        string text;
        try
        {
            text = file.Decode();
            if (!file.Encode(text).AsSpan().SequenceEqual(original)) throw new DecoderFallbackException();
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidOperationException(L.Text("无法无损读取此编码，请使用外部工具处理冲突。"));
        }

        // Worktrees using the ordinary merge style omit the base section. Build
        // a separate diff3 rendering so the editor can match unmodified sides.
        var generated = !text.Contains("|||||||", StringComparison.Ordinal)
            ? await MergeWithBaseAsync(entries, cancellationToken).ConfigureAwait(false) : null;
        return file with { MergeWithBase = generated };
    }

    public Task ResolveTextAsync(string path, GitConflictText expected, byte[] resolved, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var fullPath = RegularWorkTreeFile(path, allowMissing: false);
            var entries = await ReadAsync(["ls-files", "-u", "-z", "--", path], cancellationToken).ConfigureAwait(false);
            if (entries.Length == 0 || entries != expected.IndexEntries)
                throw new InvalidOperationException(L.Text("冲突的索引状态已经改变。请重新打开冲突编辑器。"));
            if (expected.Attribute != null &&
                (await WorkingEncodingsAsync(path + "\0", null, cancellationToken).ConfigureAwait(false))[path] != expected.Attribute)
                throw AttributeChanged();
            var temp = Path.Combine(Path.GetDirectoryName(fullPath)!, $".fluentgit-{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await output.WriteAsync(resolved, cancellationToken).ConfigureAwait(false);
                if (SourceEncodingTools.Legacy(expected.Attribute))
                {
                    var probe = Directory.CreateTempSubdirectory("FluentGit-resolution-");
                    try { await VerifyLegacyFilesAsync(probe.FullName, [(temp, expected.Attribute!)], cancellationToken).ConfigureAwait(false); }
                    finally { probe.Delete(true); }
                }
                await using (var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (input.Length != expected.Original.Length)
                        throw new InvalidOperationException(L.Text("文件已在外部更改。请重新打开冲突编辑器。"));
                    var current = new byte[expected.Original.Length];
                    await input.ReadExactlyAsync(current, cancellationToken).ConfigureAwait(false);
                    if (!current.AsSpan().SequenceEqual(expected.Original))
                        throw new InvalidOperationException(L.Text("文件已在外部更改。请重新打开冲突编辑器。"));
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Replace(temp, fullPath, null);
                }
                // Persisting the resolution and staging it constitute one user
                // action. A canceled view refresh must not interrupt its tail.
                await ReadAsync(["add", "--", path], CancellationToken.None).ConfigureAwait(false);
            }
            finally { File.Delete(temp); }
        }, cancellationToken);

    private async Task<string?> MergeWithBaseAsync(string entries, CancellationToken token)
    {
        var hashes = new string?[4];
        foreach (var entry in entries.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var meta = entry.Split('\t', 2)[0].Split(' ');
            if (meta.Length == 3 && meta[2] is "1" or "2" or "3")
                hashes[meta[2][0] - '0'] = meta[1];
        }
        if (hashes[1] is null || hashes[2] is null || hashes[3] is null) return null;

        // --object-id reads blob objects and prints the merged content with -p.
        // Older Git versions can still edit the two sides available in the worktree.
        var result = await GitProcess.RunPreviewAsync(Root,
            ["merge-file", "--object-id", "--diff3", "-p", hashes[2]!, hashes[1]!, hashes[3]!], token).ConfigureAwait(false);
        return result.Code is > 0 and <= 127 && result.Output.Text.Contains("<<<<<<<", StringComparison.Ordinal)
            ? result.Output.Text : null;
    }
}
