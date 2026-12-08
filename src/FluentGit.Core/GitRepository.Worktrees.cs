namespace FluentGit.Core;

public sealed record GitWorktree(string Path, string Head, string? Branch, bool Main, bool Current,
    bool Bare, bool Locked, bool Prunable, string Reason);

public enum WorktreeMode { ExistingBranch, NewBranch, Detached }

public sealed partial class GitRepository
{
    public async Task<IReadOnlyList<GitWorktree>> WorktreesAsync(CancellationToken cancellationToken = default)
    {
        var output = await ReadAsync(["worktree", "list", "--porcelain", "-z"], cancellationToken).ConfigureAwait(false);
        var result = new List<GitWorktree>();
        foreach (var block in output.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in Fields(block))
            {
                var split = entry.IndexOf(' ');
                attributes[split < 0 ? entry : entry[..split]] = split < 0 ? "" : entry[(split + 1)..];
            }
            var path = Path.GetFullPath(attributes["worktree"]);
            var branch = attributes.GetValueOrDefault("branch");
            if (branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true) branch = branch["refs/heads/".Length..];
            result.Add(new(path, attributes.GetValueOrDefault("HEAD", ""), branch, result.Count == 0,
                SamePath(path, Root), attributes.ContainsKey("bare"), attributes.ContainsKey("locked"),
                attributes.ContainsKey("prunable"), attributes.GetValueOrDefault("locked") ?? attributes.GetValueOrDefault("prunable", "")));
        }
        return result;
    }

    public Task CreateWorktreeAsync(string path, string start, WorktreeMode mode, string? newBranch = null,
        CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var destination = Path.GetFullPath(path, Root);
            var args = new List<string> { "worktree", "add" };
            start = RefArgument(start);
            switch (mode)
            {
                case WorktreeMode.ExistingBranch:
                    var branch = start.StartsWith("refs/heads/", StringComparison.Ordinal) ? start["refs/heads/".Length..] : start;
                    await ReadAsync(["show-ref", "--verify", "refs/heads/" + RefArgument(branch)], cancellationToken).ConfigureAwait(false);
                    start = branch;
                    break;
                case WorktreeMode.NewBranch:
                    ArgumentException.ThrowIfNullOrWhiteSpace(newBranch);
                    args.AddRange(["-b", RefArgument(newBranch)]);
                    args.Add(start.StartsWith("refs/remotes/", StringComparison.Ordinal) ? "--track" : "--no-track");
                    break;
                case WorktreeMode.Detached:
                    args.Add("--detach");
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(mode));
            }
            args.AddRange(["--", destination, start]);
            await ReadAsync(args, cancellationToken).ConfigureAwait(false);
        }, cancellationToken, allowBare: true);

    public Task RemoveWorktreeAsync(GitWorktree selected, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var trees = await WorktreesAsync(cancellationToken).ConfigureAwait(false);
            var current = trees.SingleOrDefault(tree => SamePath(tree.Path, selected.Path));
            if (current is null || current != selected)
                throw new InvalidOperationException(L.Text("工作树已经改变。请刷新后重新选择。"));
            if (current.Main || current.Current || current.Locked || current.Bare)
                throw new InvalidOperationException(L.Text("无法移除主工作树、当前工作树或已锁定的工作树。"));
            // Let Git check for changes and untracked files. Never escalate to --force.
            await ReadAsync(["worktree", "remove", "--", current.Path], cancellationToken).ConfigureAwait(false);
        }, cancellationToken, allowBare: true);

    private static bool SamePath(string left, string right) => string.Equals(Path.TrimEndingDirectorySeparator(left),
        Path.TrimEndingDirectorySeparator(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
