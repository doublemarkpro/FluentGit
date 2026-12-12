using System.Security.Cryptography;

namespace FluentGit.Core;

public sealed class DiscardReview
{
    internal DiscardReview(GitRepository owner, WorkingFile file, string? indexEntry, string? fingerprint)
        => (Owner, File, IndexEntry, Fingerprint) = (owner, file, indexEntry, fingerprint);

    internal GitRepository Owner { get; }
    public WorkingFile File { get; }
    internal string? IndexEntry { get; }
    internal string? Fingerprint { get; }
}

public sealed partial class GitRepository
{
    public string DiscardFolder => Path.Combine(_gitDirectory, "fluentgit-discarded");

    public bool HasDiscardCopies()
    {
        try
        {
            var folder = new DirectoryInfo(DiscardFolder);
            return folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && folder.EnumerateDirectories("2*").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static InvalidOperationException DiscardChanged() =>
        new(L.Text("文件内容或暂存版本已改变，未执行丢弃。请刷新后重新确认。"));

    private async Task<string?> DiscardIndexAsync(WorkingFile file, CancellationToken token)
    {
        var status = await StatusAsync(token).ConfigureAwait(false);
        if (!status.Files.Contains(file) || !file.Unstaged || file.Conflict) throw DiscardChanged();
        var entries = Fields(await ReadAsync(["ls-files", "--stage", "-z", "--", file.Path], token).ConfigureAwait(false));
        if (file.IndexStatus == '?' && file.WorkTreeStatus == '?')
        {
            if (entries.Length != 0) throw DiscardChanged();
            return null;
        }
        if (entries.Length != 1 || !(entries[0].StartsWith("100644 ", StringComparison.Ordinal) ||
            entries[0].StartsWith("100755 ", StringComparison.Ordinal)) || !entries[0].EndsWith(" 0\t" + file.Path, StringComparison.Ordinal))
            throw new InvalidOperationException(L.Text("只能还原已暂存版本中存在的普通文件。"));
        return entries[0];
    }

    private static FileStream OpenDiscardFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task<string> FingerprintAsync(Stream file, CancellationToken token) =>
        Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));

    public async Task<DiscardReview> ReviewDiscardAsync(WorkingFile file, CancellationToken token = default)
    {
        var entry = await DiscardIndexAsync(file, token).ConfigureAwait(false);
        var path = RegularWorkTreeFile(file.Path, allowMissing: entry != null);
        if (!File.Exists(path) && file.WorkTreeStatus == 'D') return new(this, file, entry, null);
        await using var input = OpenDiscardFile(path);
        return new(this, file, entry, await FingerprintAsync(input, token).ConfigureAwait(false));
    }

    // The caller owns the native recycle-bin operation. Headless callers move the
    // original into local recovery instead. Never fall back to permanent deletion.
    public Task DiscardAsync(DiscardReview review, Action<string>? recycle = null, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            if (review.Owner != this) throw DiscardChanged();
            var file = review.File;
            if (await DiscardIndexAsync(file, cancellationToken).ConfigureAwait(false) != review.IndexEntry)
                throw DiscardChanged();
            var path = RegularWorkTreeFile(file.Path, allowMissing: review.Fingerprint == null);
            var destination = Directory.CreateDirectory(DiscardFolder);
            if (destination.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(L.Text("不能将恢复副本保存到链接目录。"));
            var id = NewDiscardId();
            var scratch = Path.Combine(DiscardFolder, ".pending-" + id);
            try
            {
                // Materialize the index with Git's checkout conversions off the live path.
                // A slow filter or a failed checkout must not overwrite a later editor save.
                var staged = Path.Combine(scratch, file.Path);
                if (review.IndexEntry != null)
                {
                    await ReadAsync(["checkout-index", "--prefix=" + scratch.Replace('\\', '/') + "/", "--", file.Path],
                        cancellationToken).ConfigureAwait(false);
                    if (await DiscardIndexAsync(file, cancellationToken).ConfigureAwait(false) != review.IndexEntry ||
                        !File.Exists(staged) || File.GetAttributes(staged).HasFlag(FileAttributes.ReparsePoint)) throw DiscardChanged();
                }
                RegularWorkTreeFile(file.Path, allowMissing: review.Fingerprint == null);
                if (review.Fingerprint == null)
                {
                    if (Path.Exists(path)) throw DiscardChanged();
                    cancellationToken.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.Move(staged, path);
                    return;
                }
                await using var input = OpenDiscardFile(path);
                if (await FingerprintAsync(input, cancellationToken).ConfigureAwait(false) != review.Fingerprint)
                    throw DiscardChanged();
                cancellationToken.ThrowIfCancellationRequested();
                var backup = Path.Combine(DiscardFolder, id, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                if (review.IndexEntry != null)
                    File.Replace(staged, path, backup);
                else if (recycle == null)
                    File.Move(path, backup);
                else
                {
                    // Shell recycling may be disabled on removable or network drives.
                    File.Copy(path, backup);
                    recycle(path);
                }
            }
            finally
            {
                if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
            }
        }, cancellationToken);

    private string RegularWorkTreeFile(string path, bool allowMissing)
    {
        RequireWorkingTree();
        return RegularFileUnder(Root, path, allowMissing);
    }

    private static string RegularFileUnder(string root, string path, bool allowMissing)
    {
        var parts = path.Split(['/', '\\']);
        if (Path.IsPathRooted(path) || parts.Any(p => string.IsNullOrEmpty(p) || p.EndsWith('.') || p.EndsWith(' ') ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            p.Equals("git~1", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(L.Text("文件路径必须指向仓库内的文件。"), nameof(path));
        var item = root;
        for (var i = 0; i < parts.Length; i++)
        {
            item = Path.Combine(item, parts[i]);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(item); }
            catch (FileNotFoundException) when (allowMissing) { continue; }
            catch (DirectoryNotFoundException) when (allowMissing) { continue; }
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Device))
                throw new InvalidOperationException(L.Text("路径含有链接或设备，无法执行此文件操作。"));
            if (attributes.HasFlag(FileAttributes.Directory) != (i < parts.Length - 1))
                throw new InvalidOperationException(L.Text("此操作仅支持单个普通文件。"));
        }
        return item;
    }
}
