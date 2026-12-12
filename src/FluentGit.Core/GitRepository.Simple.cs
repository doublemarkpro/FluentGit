using System.Text;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public async Task<SimpleProject> DetectProjectAsync(RepositorySnapshot state, CancellationToken token = default)
    {
        var tracked = Fields(await ReadAsync(["ls-files", "--cached", "-z"], token).ConfigureAwait(false));
        return SimpleProject.Detect(tracked.Concat(state.Changes.Where(c => c.IndexStatus == '?').Select(c => c.Path)));
    }

    public bool SimpleSelectable(WorkingFile file) =>
        !file.Conflict && !(file.Staged && file.Unstaged) && !file.Path.EndsWith('/') &&
        !Directory.Exists(Path.Combine(Root, file.Path)) &&
        // A new file at a rename's old path would also be picked up by commit --only.
        (file.OriginalPath == null || file.IndexStatus != 'R' && file.WorkTreeStatus != 'R' ||
            !Path.Exists(Path.Combine(Root, file.OriginalPath)));

    private async Task CheckSimpleBranchAsync(RepositorySnapshot snapshot, CancellationToken token)
    {
        var branch = snapshot.Branches.FirstOrDefault(b => b.Current);
        if (snapshot.Detached || snapshot.Operation != null || IsBisecting ||
            await CurrentOperationAsync(token).ConfigureAwait(false) != null ||
            Directory.Exists(Path.Combine(_gitDirectory, "sequencer")))
            throw new InvalidOperationException(L.Text("当前仓库正在执行其他操作，请先在专业模式中处理。"));
        var current = (await ReadAsync(["symbolic-ref", "-q", "HEAD"], token).ConfigureAwait(false)).TrimEnd();
        if (current != "refs/heads/" + snapshot.Branch ||
            (snapshot.HasHead && await ResolveCommitAsync("HEAD", token).ConfigureAwait(false) != branch?.Hash))
            throw new InvalidOperationException(L.Text("分支或版本已改变，请刷新后重新选择。"));
    }

    // Only local filenames and a small sample of text are inspected. Never display matched credentials.
    public async Task<IReadOnlyList<string>> SimpleWarningsAsync(IEnumerable<string> paths, SimpleProject project)
    {
        var warnings = new List<string>();
        byte[] sample = new byte[64 * 1024];
        foreach (var path in paths)
        {
            var kind = project.Classify(path);
            if (kind is SimpleFileKind.Sensitive or SimpleFileKind.Output or SimpleFileKind.Firmware)
            {
                warnings.Add(path);
                continue;
            }
            string full = Path.Combine(Root, path);
            if (!File.Exists(full) || File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint)) continue;
            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
            int n = await stream.ReadAtLeastAsync(sample, sample.Length, false).ConfigureAwait(false);
            if (ContainsCredential(sample.AsSpan(0, n)))
                warnings.Add(path);
        }
        return warnings;
    }

    internal static bool ContainsCredential(ReadOnlySpan<byte> sample) =>
        !sample.Contains((byte)0) && CredentialMarker().IsMatch(Encoding.UTF8.GetString(sample));

    [GeneratedRegex("""(?i)-----BEGIN [\w ]*PRIVATE KEY-----|(?:gh[pousr]_|github_pat_)[a-z0-9_]{20,}|\b(?:password|passwd|api[_-]?key|access[_-]?token|client[_-]?secret)["']?\s*[:=]\s*["']?[^\s"']{4,}""")]
    private static partial Regex CredentialMarker();

    public Task SaveVersionAsync(RepositorySnapshot snapshot, IEnumerable<string> selection, string message, CancellationToken token = default)
        => SaveVersionCoreAsync(snapshot, selection, message, null, token);

    private Task SaveVersionCoreAsync(RepositorySnapshot snapshot, IEnumerable<string> selection, string message,
        SimpleSaveReview? review, CancellationToken token)
    {
        var paths = selection.ToHashSet(StringComparer.Ordinal);
        if (paths.Count == 0) throw new ArgumentException(L.Text("请先勾选文件。"));
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException(L.Text("请填写版本说明。"));
        return WriteAsync(async () =>
        {
            // Let Git prepare a partial commit against a copy of the index. Even a failed
            // hook must not leave newly selected files staged or touch existing staged work.
            string index = Path.Combine(_gitDirectory, "index");
            string temporary = Path.Combine(_gitDirectory, "fluentgit-" + Guid.NewGuid().ToString("N") + ".index");
            using var guard = new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            await CheckSimpleBranchAsync(snapshot, token).ConfigureAwait(false);
            var status = await StatusAsync(token).ConfigureAwait(false);
            var selected = status.Files.Where(f => paths.Contains(f.Path)).ToArray();
            var original = snapshot.Changes.Where(f => paths.Contains(f.Path)).ToHashSet();
            if (status.HasHead != snapshot.HasHead || status.Files.Any(f => f.Conflict) || selected.Length != paths.Count ||
                original.Count != paths.Count || selected.Any(f => !original.Contains(f) || !SimpleSelectable(f)))
                throw new InvalidOperationException(L.Text("所选文件已变化或包含部分暂存的改动，请刷新或切换到专业模式。"));

            if (review != null) await VerifySelectionAsync(review, token).ConfigureAwait(false);
            var targets = new HashSet<string>(paths, StringComparer.Ordinal);
            foreach (var file in selected)
                if ((file.IndexStatus == 'R' || file.WorkTreeStatus == 'R') && file.OriginalPath != null)
                    targets.Add(file.OriginalPath);
            if (targets.Any(p => p.Contains('\0') || p.Length == 0))
                throw new InvalidOperationException(L.Text("无效的文件路径。"));
            var environment = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = temporary };
            async Task Run(string[] args, IEnumerable<string> names)
            {
                var input = string.Join('\0', names) + '\0';
                (await GitProcess.RunAsync(Root, args, token, input, environment).ConfigureAwait(false)).EnsureSuccess();
            }
            try
            {
                if (File.Exists(index)) File.Copy(index, temporary);
                var added = selected.Where(f => f.IndexStatus == '?').Select(f => f.Path).ToArray();
                if (added.Length != 0)
                    await Run(["add", "--pathspec-from-file=-", "--pathspec-file-nul"], added).ConfigureAwait(false);
                await Run(["commit", "--only", "-m", message.Trim(), "--pathspec-from-file=-", "--pathspec-file-nul"], targets).ConfigureAwait(false);
                File.Move(temporary, index, true);
            }
            finally
            {
                File.Delete(temporary);
                File.Delete(temporary + ".lock");
            }
        }, token);
    }
}
