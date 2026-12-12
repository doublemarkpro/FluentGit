namespace FluentGit.Core;

public sealed class SimpleRecovery
{
    internal SimpleRecovery(GitRepository owner, RepositorySnapshot state, GitComparison comparison)
    {
        Owner = owner;
        State = state;
        Comparison = comparison;
        Branch = $"recover/{comparison.RightHash[..9]}-{Guid.NewGuid().ToString("N")[..6]}";
    }

    internal GitRepository Owner { get; }
    internal RepositorySnapshot State { get; }
    public GitComparison Comparison { get; }
    public string Branch { get; }
    public string OriginalBranch => State.Branch;
    public bool CanSwitch => State.Changes.Count == 0 && !State.Detached && State.Operation == null && !Owner.IsBisecting;
}

public sealed partial class GitRepository
{
    public Task ReturnFromRecoveryAsync(RepositorySnapshot state, string target, CancellationToken token = default)
        => WriteAsync(async () =>
        {
            var original = state.Branches.FirstOrDefault(b => !b.Remote && b.Name == target);
            if (original == null || original.Current || !state.Branch.StartsWith("recover/", StringComparison.Ordinal))
                throw new InvalidOperationException(L.Text("原分支已改变，请在专业模式中选择分支。"));
            if ((await StatusAsync(token).ConfigureAwait(false)).Files.Count > 0)
                throw new InvalidOperationException(L.Text("请先保存或处理本机改动，再返回原分支。"));
            await CheckSimpleBranchAsync(state, token).ConfigureAwait(false);
            if (await ResolveCommitAsync("refs/heads/" + target, token).ConfigureAwait(false) != original.Hash)
                throw new InvalidOperationException(L.Text("原分支已改变，请在专业模式中选择分支。"));
            token.ThrowIfCancellationRequested();
            await ReadAsync(["switch", "--no-guess", "--no-overwrite-ignore", "--no-recurse-submodules",
                "--", target], CancellationToken.None).ConfigureAwait(false);
        }, token);

    public async Task<SimpleRecovery> ReviewRecoveryAsync(string version, CancellationToken token = default)
    {
        RequireWorkingTree();
        var state = await SnapshotAsync(token).ConfigureAwait(false);
        var head = state.Branches.FirstOrDefault(b => b.Current)?.Hash ?? await ResolveCommitAsync("HEAD", token).ConfigureAwait(false);
        return new(this, state, await CompareAsync(head, version, token).ConfigureAwait(false));
    }

    // Keep the current branch intact. A dirty worktree may only recover into a separate directory.
    public async Task RecoverVersionAsync(SimpleRecovery review, string? newFolder, CancellationToken token = default)
    {
        if (review.Owner != this) throw new InvalidOperationException(L.Text("请在原仓库中找回版本。"));
        var commit = review.Comparison.RightHash;
        if (newFolder != null)
        {
            var fullPath = Path.GetFullPath(newFolder);
            bool Inside(string root) => fullPath.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
            if (Path.Exists(fullPath) || Inside(Root) || Inside(_commonDirectory) || Inside(_gitDirectory))
                throw new InvalidOperationException(L.Text("请选择仓库外的新目录，已有目录不会被覆盖。"));
            for (var parent = Directory.GetParent(fullPath); parent != null; parent = parent.Parent)
                if (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidOperationException(L.Text("请选择不经过链接的恢复目录。"));
            token.ThrowIfCancellationRequested();
            await CreateWorktreeAsync(fullPath, commit, WorktreeMode.NewBranch, review.Branch, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        await WriteAsync(async () =>
        {
            if (!review.CanSwitch || (await StatusAsync(token).ConfigureAwait(false)).Files.Count > 0)
                throw new InvalidOperationException(L.Text("当前目录还有改动，请在新目录找回，或先保存本机版本。"));
            await CheckSimpleBranchAsync(review.State, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await ReadAsync(["switch", "--no-overwrite-ignore", "--no-recurse-submodules", "--no-track",
                "-c", review.Branch, commit], CancellationToken.None).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }
}
