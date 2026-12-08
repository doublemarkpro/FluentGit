namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public Task DiscardAsync(WorkingFile file, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
            if (!status.Files.Contains(file) || !file.Unstaged || file.Conflict)
                throw new InvalidOperationException(L.Text("文件状态已经改变。请刷新并重新选择。"));
            var untracked = file.IndexStatus == '?' && file.WorkTreeStatus == '?';
            var entries = Fields(await ReadAsync(["ls-files", "--stage", "-z", "--", file.Path], cancellationToken).ConfigureAwait(false));
            var fullPath = RegularWorkTreeFile(file.Path, allowMissing: !untracked);
            if (untracked)
            {
                if (entries.Length != 0) throw new InvalidOperationException(L.Text("文件已被跟踪。请刷新并重新选择。"));
                cancellationToken.ThrowIfCancellationRequested();
                File.Delete(fullPath);
                return;
            }
            // A single regular stage-zero entry excludes submodules, directories and conflicted/deleted index entries.
            if (entries.Length != 1 || !(entries[0].StartsWith("100644 ", StringComparison.Ordinal) ||
                entries[0].StartsWith("100755 ", StringComparison.Ordinal)) || !entries[0].EndsWith(" 0\t" + file.Path, StringComparison.Ordinal))
                throw new InvalidOperationException(L.Text("只能还原已暂存版本中存在的普通文件。"));
            await ReadAsync(["restore", "--worktree", "--", file.Path], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private string RegularWorkTreeFile(string path, bool allowMissing)
    {
        RequireWorkingTree();
        var parts = path.Split(['/', '\\']);
        if (Path.IsPathRooted(path) || parts.Any(p => string.IsNullOrEmpty(p) || p is "." or ".." ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(L.Text("文件路径必须指向仓库内的文件。"), nameof(path));
        var item = Root;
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
