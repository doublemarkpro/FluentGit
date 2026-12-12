namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public Task StageAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
        => ChangeIndexAsync(paths, stage: true, cancellationToken);

    public Task UnstageAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
        => ChangeIndexAsync(paths, stage: false, cancellationToken);

    private Task ChangeIndexAsync(IEnumerable<string> paths, bool stage, CancellationToken token)
    {
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0) return Task.CompletedTask;
        return WriteAsync(async () =>
        {
            var status = await StatusAsync(token).ConfigureAwait(false);
            var targets = new HashSet<string>(selected, StringComparer.Ordinal);
            foreach (var file in status.Files.Where(f => selected.Contains(f.Path)))
                if ((stage ? file.WorkTreeStatus : file.IndexStatus) == 'R' && file.OriginalPath is { } original)
                    targets.Add(original);
            if (targets.Any(p => string.IsNullOrEmpty(p) || p.Contains('\0'))) throw new ArgumentException(L.Text("无效的文件路径。"));
            var stdin = string.Join('\0', targets) + '\0';
            string[] args = stage
                ? ["add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"]
                : status.HasHead
                    ? ["restore", "--staged", "--pathspec-from-file=-", "--pathspec-file-nul"]
                    : ["rm", "--cached", "-rf", "--ignore-unmatch", "--pathspec-from-file=-", "--pathspec-file-nul"];
            await ReadAsync(args, token, stdin).ConfigureAwait(false);
        }, token);
    }

    public Task StagePatchAsync(string patch, bool reverse = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(patch)) throw new ArgumentException(L.Text("补丁不能为空。"), nameof(patch));
        var args = new List<string> { "apply", "--cached", "--recount", "--whitespace=nowarn", "--unidiff-zero" };
        if (reverse) args.Add("--reverse");
        args.Add("-");
        return CommandAsync(args, cancellationToken, patch);
    }

    public Task CommitAsync(string message, bool amend = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException(L.Text("请输入提交说明。"), nameof(message));
        var args = new List<string> { "commit", "-F", "-" };
        if (amend) args.Add("--amend");
        return CommandAsync(args, cancellationToken, message);
    }

    public Task FetchAsync(string? remote = null, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            if (remote is null && Lines(await ReadAsync(["remote"], cancellationToken).ConfigureAwait(false)).Length == 0) return;
            await ReadAsync(["fetch", remote is null ? "--all" : RefArgument(remote)], cancellationToken).ConfigureAwait(false);
            RecordSuccessfulFetch();
        }, cancellationToken, allowBare: true);

    public Task PullAsync(CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            await ReadAsync(["pull", "--no-edit"], cancellationToken).ConfigureAwait(false);
            RecordSuccessfulFetch();
        }, cancellationToken);

    public Task PushAsync(string? remote = null, bool setUpstream = false, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "push" };
        if (setUpstream) args.Add("--set-upstream");
        if (remote is not null || setUpstream)
        {
            args.Add(RefArgument(remote ?? "origin"));
            args.Add("HEAD");
        }
        return CommandAsync(args, cancellationToken);
    }

    public Task CheckoutAsync(string revision, CancellationToken cancellationToken = default)
        => CommandAsync(["checkout", RefArgument(revision), "--"], cancellationToken);

    public Task CreateBranchAsync(string name, string? start = null, bool checkout = false, CancellationToken cancellationToken = default)
    {
        var args = checkout ? new List<string> { "checkout", "-b" } : ["branch"];
        args.Add(RefArgument(name));
        if (start is not null) args.Add(RefArgument(start));
        return CommandAsync(args, cancellationToken);
    }

    public Task DeleteBranchAsync(string name, CancellationToken cancellationToken = default)
        => CommandAsync(["branch", "-d", RefArgument(name)], cancellationToken);

    public Task RenameBranchAsync(string oldName, string newName, CancellationToken cancellationToken = default)
        => CommandAsync(["branch", "-m", RefArgument(oldName), RefArgument(newName)], cancellationToken);

    public Task CreateTagAsync(string name, string revision = "HEAD", CancellationToken cancellationToken = default)
        => CommandAsync(["tag", RefArgument(name), RefArgument(revision)], cancellationToken);

    public Task DeleteTagAsync(string name, CancellationToken cancellationToken = default)
        => CommandAsync(["tag", "-d", RefArgument(name)], cancellationToken);

    public Task AddRemoteAsync(string name, string url, CancellationToken cancellationToken = default)
        => CommandAsync(["remote", "add", "--", RefArgument(name), url], cancellationToken);

    public Task RemoveRemoteAsync(string name, CancellationToken cancellationToken = default)
        => CommandAsync(["remote", "remove", RefArgument(name)], cancellationToken);

    public async Task<string> RemoteUrlAsync(string name, CancellationToken cancellationToken = default)
        => (await ReadAsync(["remote", "get-url", RefArgument(name)], cancellationToken).ConfigureAwait(false)).TrimEnd('\r', '\n');

    public Task SetRemoteUrlAsync(string name, string url, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return CommandAsync(["remote", "set-url", "--", RefArgument(name), url], cancellationToken);
    }

    public Task MergeAsync(string revision, CancellationToken cancellationToken = default)
        => CommandAsync(["merge", "--no-edit", RefArgument(revision)], cancellationToken);

    public Task RebaseAsync(string revision, CancellationToken cancellationToken = default)
        => CommandAsync(["rebase", RefArgument(revision)], cancellationToken);

    public Task CherryPickAsync(string hash, CancellationToken cancellationToken = default)
        => CommandAsync(["cherry-pick", RefArgument(hash)], cancellationToken);

    public Task RevertAsync(string hash, CancellationToken cancellationToken = default)
        => CommandAsync(["revert", "--no-edit", RefArgument(hash)], cancellationToken);

    public Task StashAsync(string message, CancellationToken cancellationToken = default)
        => SaveStashAsync(message, includeUntracked: true, keepIndex: false, cancellationToken);

    public Task SaveStashAsync(string message, bool includeUntracked, bool keepIndex, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var args = new List<string> { "stash", "push" };
            if (includeUntracked) args.Add("--include-untracked");
            if (keepIndex) args.Add("--keep-index");
            if (!string.IsNullOrWhiteSpace(message)) args.AddRange(["-m", message]);
            // Full stashes receive no user pathspec. Git uses a magic root pathspec internally to clean untracked files.
            var result = await GitProcess.RunAsync(Root, args, cancellationToken, literalPathspecs: false).ConfigureAwait(false);
            result.EnsureSuccess();
        }, cancellationToken);

    public Task ApplyStashAsync(string name, bool pop = false, CancellationToken cancellationToken = default)
        => CommandAsync(["stash", pop ? "pop" : "apply", RefArgument(name)], cancellationToken);

    public Task DropStashAsync(string name, CancellationToken cancellationToken = default)
        => CommandAsync(["stash", "drop", RefArgument(name)], cancellationToken);

    public Task ResolveAsync(string path, bool ours, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var entries = Fields(await ReadAsync(["ls-files", "-u", "-z", "--", path], cancellationToken).ConfigureAwait(false));
            if (entries.Length == 0) throw new GitException(L.Text("该文件已无待解决的冲突。"), -1);
            var wantedStage = ours ? " 2" : " 3";
            if (entries.Any(entry => entry[..entry.IndexOf('\t')].EndsWith(wantedStage, StringComparison.Ordinal)))
            {
                await ReadAsync(["checkout", ours ? "--ours" : "--theirs", "--", path], cancellationToken).ConfigureAwait(false);
                await ReadAsync(["add", "--", path], cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // That side deleted the file. Recording the deletion resolves this path's conflict.
                await ReadAsync(["rm", "--", path], cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

    public Task ContinueAsync(CancellationToken cancellationToken = default) => FinishOperationAsync("--continue", cancellationToken);
    public Task AbortAsync(CancellationToken cancellationToken = default) => FinishOperationAsync("--abort", cancellationToken);

    private Task FinishOperationAsync(string action, CancellationToken token)
        => WriteAsync(async () =>
        {
            var operation = await CurrentOperationAsync(token).ConfigureAwait(false) ?? throw new GitException(L.Text("当前没有进行中的合并、变基或提交操作。"), -1);
            await ReadAsync([operation, action], token).ConfigureAwait(false);
        }, token);

    private Task CommandAsync(IEnumerable<string> args, CancellationToken token, string? input = null, bool literalPathspecs = true)
        => WriteAsync(() => ReadAsync(args, token, input, literalPathspecs), token,
            allowBare: args.FirstOrDefault() is "branch" or "tag" or "remote" or "config" or "push" or "fetch");

    private async Task WriteAsync(Func<Task> action, CancellationToken token, bool allowBare = false)
    {
        if (IsBare && !allowBare) RequireWorkingTree();
        await _writeLock.WaitAsync(token).ConfigureAwait(false);
        try { await action().ConfigureAwait(false); }
        finally { _writeLock.Release(); }
    }
}
