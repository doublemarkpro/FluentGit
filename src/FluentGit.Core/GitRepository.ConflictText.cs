using System.Text;

namespace FluentGit.Core;

public sealed record GitConflictText(byte[] Original, string IndexEntries, string? MergeWithBase);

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
        string text;
        try { text = new UTF8Encoding(false, true).GetString(original); }
        catch (DecoderFallbackException) { throw new InvalidOperationException(L.Text("此文件无法作为 UTF-8 文本编辑，可以按整个文件解决。")); }
        if (text.Contains('\0'))
            throw new InvalidOperationException(L.Text("二进制冲突可以按整个文件解决。"));

        // Worktrees using the ordinary merge style omit the base section. Build
        // a separate diff3 rendering so the editor can match unmodified sides.
        var generated = !text.Contains("|||||||", StringComparison.Ordinal)
            ? await MergeWithBaseAsync(entries, cancellationToken).ConfigureAwait(false) : null;
        return new(original, entries, generated);
    }

    public Task ResolveTextAsync(string path, GitConflictText expected, byte[] resolved, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var fullPath = RegularWorkTreeFile(path, allowMissing: false);
            var entries = await ReadAsync(["ls-files", "-u", "-z", "--", path], cancellationToken).ConfigureAwait(false);
            if (entries.Length == 0 || entries != expected.IndexEntries)
                throw new InvalidOperationException(L.Text("冲突的索引状态已经改变。请重新打开冲突编辑器。"));
            var temp = Path.Combine(Path.GetDirectoryName(fullPath)!, $".fluentgit-{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await output.WriteAsync(resolved, cancellationToken).ConfigureAwait(false);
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
        var result = await GitProcess.RunAsync(Root,
            ["merge-file", "--object-id", "--diff3", "-p", hashes[2]!, hashes[1]!, hashes[3]!], token).ConfigureAwait(false);
        return result.ExitCode is > 0 and <= 127 && result.Output.Contains("<<<<<<<", StringComparison.Ordinal)
            ? result.Output : null;
    }
}
