using System.IO.Compression;
using System.Globalization;

namespace FluentGit.Core;

public sealed class LocalSnapshot
{
    internal LocalSnapshot(GitRepository owner, string name, DateTimeOffset created, string[] paths) =>
        (Owner, Name, Created, Paths) = (owner, name, created, paths);
    internal GitRepository Owner { get; }
    internal string Name { get; }
    public DateTimeOffset Created { get; }
    public IReadOnlyList<string> Paths { get; }
    public override string ToString() => Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + "  ·  " + Paths.Count;
}

public sealed record SnapshotResult(bool Created, int Files, int Skipped);

public sealed partial class GitRepository
{
    private const int SnapshotFileLimit = 4 * 1024 * 1024;
    private const int SnapshotTotalLimit = 16 * 1024 * 1024;
    private const int SnapshotCountLimit = 20;
    private const string SnapshotStamp = "yyyyMMdd-HHmmss-fff";
    private string SnapshotRoot => Path.Combine(_gitDirectory, "fluentgit-snapshots");

    public async Task<DiscardRestore> ReviewVersionFileAsync(string commit, string path, CancellationToken token = default)
    {
        RequireWorkingTree();
        RegularWorkTreeFile(path, true);
        if (commit.Length is not (40 or 64) || !commit.All(Uri.IsHexDigit))
            throw new ArgumentException(L.Text("无效的提交哈希。"));
        var tree = Fields(await ReadAsync(["ls-tree", "-z", commit, "--", path], token).ConfigureAwait(false));
        if (tree.Length != 1 || !tree[0].EndsWith("\t" + path, StringComparison.Ordinal) ||
            !(tree[0].StartsWith("100644 blob ", StringComparison.Ordinal) || tree[0].StartsWith("100755 blob ", StringComparison.Ordinal)))
            throw new InvalidOperationException(L.Text("所选版本没有此普通文件，请选择其他版本。"));
        var blob = tree[0].Split('\t')[0].Split(' ')[2];
        var bytes = await GitProcess.FilteredBlobAsync(Root, blob, path, 32 * 1024 * 1024, token).ConfigureAwait(false);
        return await ReviewRestoreAsync(new DiscardCopy(this, "", path, DateTime.Now, bytes.Length) { Pinned = bytes }, token)
            .ConfigureAwait(false);
    }

    private static bool IsSnapshotName(string name, out DateTimeOffset date)
    {
        date = default;
        return name.Length == 88 && name[19] == '-' && name.EndsWith(".zip", StringComparison.Ordinal) &&
            name[20..84].All(Uri.IsHexDigit) && DateTimeOffset.TryParseExact(name.AsSpan(0, 19), SnapshotStamp,
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date);
    }

    private IEnumerable<FileInfo> SnapshotFiles()
    {
        RequireWorkingTree();
        var dir = new DirectoryInfo(SnapshotRoot);
        if (!dir.Exists) return [];
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(L.Text("快照目录不能是链接。"));
        return dir.EnumerateFiles("*.zip").Where(f => IsSnapshotName(f.Name, out _) && f.Length <= SnapshotTotalLimit + 1024 * 1024 &&
            !f.Attributes.HasFlag(FileAttributes.ReparsePoint)).OrderByDescending(f => f.Name, StringComparer.Ordinal);
    }

    public Task<IReadOnlyList<LocalSnapshot>> LocalSnapshotsAsync(CancellationToken token = default) =>
        Task.Run<IReadOnlyList<LocalSnapshot>>(() =>
        {
            var history = new List<LocalSnapshot>();
            foreach (var f in SnapshotFiles())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var zip = ZipFile.OpenRead(f.FullName);
                    if (!IsSnapshotName(f.Name, out var date) || zip.Entries.Count is < 1 or > 100) continue;
                    history.Add(new(this, f.Name, date, zip.Entries.Select(e => e.FullName).ToArray()));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
            return history;
        }, token);

    public async Task<SnapshotResult> CaptureLocalSnapshotAsync(CancellationToken token = default)
    {
        SnapshotResult result = new(false, 0, 0);
        await WriteAsync(async () =>
        {
            var state = await StatusAsync(token).ConfigureAwait(false);
            if (state.Files.Count == 0) return;
            var tracked = Fields(await ReadAsync(["ls-files", "-z"], token).ConfigureAwait(false));
            var project = SimpleProject.Detect(tracked.Concat(state.Files.Select(f => f.Path)));
            var directory = Directory.CreateDirectory(SnapshotRoot);
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(L.Text("快照目录不能是链接。"));
            string stage = Path.Combine(directory.FullName, Guid.NewGuid().ToString("N") + ".part");
            int count = 0, skipped = 0, total = 0;
            try
            {
                using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (var file in state.Files.DistinctBy(f => f.Path).OrderBy(f => f.Path, StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        if (file.Conflict || count >= 100 || file.Path.EndsWith('/') ||
                            project.Classify(file.Path) is SimpleFileKind.Output or SimpleFileKind.Firmware or SimpleFileKind.Sensitive)
                        { skipped++; continue; }
                        byte[] data;
                        try
                        {
                            var name = RegularWorkTreeFile(file.Path, false);
                            await using var input = OpenDiscardFile(name);
                            if (input.Length > SnapshotFileLimit || total + input.Length > SnapshotTotalLimit)
                            { skipped++; continue; }
                            data = new byte[input.Length];
                            await input.ReadExactlyAsync(data, token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                        { skipped++; continue; }
                        if (ContainsCredential(data)) { skipped++; continue; }
                        var entry = zip.CreateEntry(file.Path, CompressionLevel.Fastest);
                        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                        await using var output = entry.Open();
                        await output.WriteAsync(data, token).ConfigureAwait(false);
                        total += data.Length;
                        count++;
                    }
                }
                result = new(false, count, skipped);
                if (count == 0) return;
                await using var archived = OpenDiscardFile(stage);
                var hash = await FingerprintAsync(archived, token).ConfigureAwait(false);
                var previous = SnapshotFiles().FirstOrDefault();
                if (previous != null && previous.Name[20..84] == hash)
                {
                    await using var existing = OpenDiscardFile(previous.FullName);
                    if (await FingerprintAsync(existing, token).ConfigureAwait(false) == hash) return;
                }
                var stamp = DateTimeOffset.UtcNow.ToString(SnapshotStamp, CultureInfo.InvariantCulture);
                token.ThrowIfCancellationRequested();
                File.Move(stage, Path.Combine(SnapshotRoot, stamp + "-" + hash + ".zip"));
                result = new(true, count, skipped);
                foreach (var old in SnapshotFiles().Skip(SnapshotCountLimit))
                {
                    token.ThrowIfCancellationRequested();
                    // Never recursively delete a directory or remove unknown or edited files.
                    await using var input = OpenDiscardFile(old.FullName);
                    if (await FingerprintAsync(input, token).ConfigureAwait(false) == old.Name[20..84]) old.Delete();
                }
            }
            finally { File.Delete(stage); }
        }, token).ConfigureAwait(false);
        return result;
    }

    public async Task<DiscardRestore> ReviewSnapshotFileAsync(LocalSnapshot snapshot, string path, CancellationToken token = default)
    {
        if (snapshot.Owner != this || !IsSnapshotName(snapshot.Name, out _) || !snapshot.Paths.Contains(path) ||
            File.GetAttributes(SnapshotRoot).HasFlag(FileAttributes.ReparsePoint)) throw RestoreChanged();
        RegularWorkTreeFile(path, true);
        var filename = RegularFileUnder(SnapshotRoot, snapshot.Name, false);
        await using var stream = OpenDiscardFile(filename);
        if (await FingerprintAsync(stream, token).ConfigureAwait(false) != snapshot.Name[20..84])
            throw new InvalidDataException(L.Text("快照校验失败，未写入文件。"));
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.GetEntry(path);
        if (entry == null || entry.Length > SnapshotFileLimit) throw RestoreChanged();
        var data = new byte[entry.Length];
        await using var input = entry.Open();
        await input.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return await ReviewRestoreAsync(new DiscardCopy(this, "", path, snapshot.Created.LocalDateTime, data.Length) { Pinned = data }, token)
            .ConfigureAwait(false);
    }
}
