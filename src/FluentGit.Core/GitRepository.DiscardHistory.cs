using System.Globalization;

namespace FluentGit.Core;

public sealed class DiscardCopy
{
    internal DiscardCopy(GitRepository owner, string id, string path, DateTime created, long length)
        => (Owner, Id, Path, Created, Length) = (owner, id, path, created, length);

    internal GitRepository Owner { get; }
    // Pinned version or snapshot bytes remain in memory until this restore review is released.
    internal byte[]? Pinned { get; init; }
    internal string Id { get; }
    public string Path { get; }
    public DateTime Created { get; }
    public long Length { get; }
}

public sealed record DiscardPreview(string? Text, bool Truncated, long Length, string Sha256);

public sealed class DiscardRestore
{
    internal DiscardRestore(DiscardCopy copy, DiscardPreview saved, DiscardPreview? current, string state)
        => (Copy, Saved, Current, State) = (copy, saved, current, state);

    public DiscardCopy Copy { get; }
    public DiscardPreview Saved { get; }
    public DiscardPreview? Current { get; }
    public bool Identical => Current?.Sha256 == Saved.Sha256;
    internal string State { get; }
}

public sealed partial class GitRepository
{
    private const string DiscardDateFormat = "yyyyMMdd-HHmmss-fff";
    private static string NewDiscardId() =>
        DateTime.Now.ToString(DiscardDateFormat, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");

    private static InvalidOperationException RestoreChanged() =>
        new(L.Text("恢复副本、工作文件或仓库状态已改变。请重新预览后再恢复。"));

    private static bool IsDiscardId(string name, out DateTime date)
    {
        date = default;
        return name.Length == 52 && name[19] == '-' && Guid.TryParseExact(name.AsSpan(20), "N", out _) &&
            DateTime.TryParseExact(name.AsSpan(0, 19), DiscardDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    public Task<IReadOnlyList<DiscardCopy>> DiscardHistoryAsync(CancellationToken token = default) =>
        Task.Run<IReadOnlyList<DiscardCopy>>(() =>
        {
            RequireWorkingTree();
            var folder = new DirectoryInfo(DiscardFolder);
            if (!folder.Exists) return [];
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(L.Text("不能将恢复副本保存到链接目录。"));
            var result = new List<DiscardCopy>();
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Device,
                IgnoreInaccessible = true, RecurseSubdirectories = true };
            foreach (var slot in folder.EnumerateDirectories())
            {
                token.ThrowIfCancellationRequested();
                if (!IsDiscardId(slot.Name, out var created) || slot.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                try
                {
                    foreach (var file in slot.EnumerateFiles("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        var path = Path.GetRelativePath(slot.FullName, file.FullName).Replace('\\', '/');
                        result.Add(new(this, slot.Name, path, created, file.Length));
                    }
                }
                catch (DirectoryNotFoundException) { } // A user may remove older copies while the list is loading.
            }
            return result.OrderByDescending(c => c.Created).ToArray();
        }, token);

    private string SavedFile(DiscardCopy copy)
    {
        if (copy.Owner != this || !IsDiscardId(copy.Id, out _) ||
            File.GetAttributes(DiscardFolder).HasFlag(FileAttributes.ReparsePoint)) throw RestoreChanged();
        return RegularFileUnder(DiscardFolder, copy.Id + "/" + copy.Path, false);
    }

    private string RestoreTarget(DiscardCopy copy)
    {
        var path = RegularWorkTreeFile(copy.Path, true);
        // A new nested repository or submodule may now own the old path.
        for (var dir = Path.GetDirectoryName(path); dir != null && !Path.TrimEndingDirectorySeparator(dir)
                 .Equals(Path.TrimEndingDirectorySeparator(Root), StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir))
            if (Path.Exists(Path.Combine(dir, ".git")))
                throw new InvalidOperationException(L.Text("目标文件已属于另一个仓库，请打开副本目录手动查看。"));
        return path;
    }

    private async Task<string> RestoreStateAsync(string path, CancellationToken token)
    {
        var index = await ReadAsync(["ls-files", "--stage", "-z", "--", path], token).ConfigureAwait(false);
        var entries = Fields(index);
        if (entries.Length > 0 && (entries.Length != 1 ||
            !(entries[0].StartsWith("100644 ", StringComparison.Ordinal) || entries[0].StartsWith("100755 ", StringComparison.Ordinal)) ||
            !entries[0].EndsWith(" 0\t" + path, StringComparison.Ordinal)))
            throw new InvalidOperationException(L.Text("目标有冲突或已不是普通文件，请先检查工作区。"));
        var branch = await ReadAsync(["status", "--branch", "--porcelain=v2", "-z", "--untracked-files=no", "--", path], token)
            .ConfigureAwait(false);
        return index + "\0" + branch;
    }

    private static async Task<DiscardPreview> PreviewDiscardFileAsync(string file, CancellationToken token)
    {
        await using var stream = OpenDiscardFile(file);
        return await PreviewDiscardStreamAsync(stream, token).ConfigureAwait(false);
    }

    private static async Task<DiscardPreview> PreviewDiscardStreamAsync(Stream stream, CancellationToken token)
    {
        const int limit = 32768;
        var bytes = new byte[Math.Min(limit, stream.Length)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        stream.Position = 0;
        var hash = await FingerprintAsync(stream, token).ConfigureAwait(false);
        var count = bytes.Length;
        var last = Array.LastIndexOf(bytes, (byte)'\n');
        if (stream.Length > limit && last >= limit / 2) count = last + 1;
        var text = bytes.Contains((byte)0) ? null : SourceEncodingTools.FileText(bytes.AsSpan(0, count), PreviewEncoding.Auto);
        return new(text, stream.Length > count, stream.Length, hash);
    }

    public async Task<DiscardRestore> ReviewRestoreAsync(DiscardCopy copy, CancellationToken token = default)
    {
        if (copy.Owner != this) throw RestoreChanged();
        var target = RestoreTarget(copy);
        var state = await RestoreStateAsync(copy.Path, token).ConfigureAwait(false);
        await using Stream source = copy.Pinned is { } bytes ? new MemoryStream(bytes, false) : OpenDiscardFile(SavedFile(copy));
        var preview = await PreviewDiscardStreamAsync(source, token).ConfigureAwait(false);
        var current = File.Exists(target) ? await PreviewDiscardFileAsync(target, token).ConfigureAwait(false) : null;
        return new(copy, preview, current, state);
    }

    public Task RestoreDiscardAsync(DiscardRestore review, CancellationToken token = default) =>
        WriteAsync(async () =>
        {
            var copy = review.Copy;
            if (copy.Owner != this) throw RestoreChanged();
            var target = RestoreTarget(copy);
            if (review.Identical) return;
            if (Directory.CreateDirectory(DiscardFolder).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw RestoreChanged();
            var id = NewDiscardId();
            var temp = Path.Combine(DiscardFolder, ".pending-" + id);
            // Never transcode or pass the saved bytes through Git checkout filters.
            await using Stream input = copy.Pinned is { } bytes ? new MemoryStream(bytes, false) : OpenDiscardFile(SavedFile(copy));
            var staged = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 65536, FileOptions.Asynchronous);
            try
            {
                // ReplaceFileW needs exclusive access to the replacement file.
                await using (staged.ConfigureAwait(false))
                {
                    await input.CopyToAsync(staged, token).ConfigureAwait(false);
                    await staged.FlushAsync(token).ConfigureAwait(false);
                    staged.Position = 0;
                    if (await FingerprintAsync(staged, token).ConfigureAwait(false) != review.Saved.Sha256 ||
                        await RestoreStateAsync(copy.Path, token).ConfigureAwait(false) != review.State) throw RestoreChanged();
                    if (copy.Pinned is null) SavedFile(copy);
                    RestoreTarget(copy);
                }
                token.ThrowIfCancellationRequested();
                if (review.Current == null)
                {
                    if (Path.Exists(target)) throw RestoreChanged();
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    RestoreTarget(copy);
                    File.Move(temp, target);
                }
                else
                {
                    if (!File.Exists(target)) throw RestoreChanged();
                    await using var current = OpenDiscardFile(target);
                    if (await FingerprintAsync(current, token).ConfigureAwait(false) != review.Current.Sha256)
                        throw RestoreChanged();
                    token.ThrowIfCancellationRequested();
                    var backup = Path.Combine(DiscardFolder, id, copy.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Replace(temp, target, backup);
                }
            }
            finally { File.Delete(temp); }
        }, token);
}
