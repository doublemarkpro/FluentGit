namespace FluentGit.Core;

public enum PullStrategy { FastForwardOnly, Merge, Rebase }

public sealed partial class GitRepository
{
    private static (int Ahead, int Behind) TrackingCounts(string status)
    {
        int ahead = 0, behind = 0;
        foreach (var part in status.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("ahead ", StringComparison.Ordinal)) int.TryParse(part[6..], out ahead);
            if (part.StartsWith("behind ", StringComparison.Ordinal)) int.TryParse(part[7..], out behind);
        }
        return (ahead, behind);
    }

    public Task PushBranchAsync(string localBranch, string remote, string remoteBranch, bool setUpstream = false,
        string? expectedRemoteTip = null, bool followTags = false, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var destination = await RemoteBranchRefAsync(remote, remoteBranch, cancellationToken).ConfigureAwait(false);
            var source = "refs/heads/" + RefArgument(localBranch);
            await ReadAsync(["check-ref-format", source], cancellationToken).ConfigureAwait(false);
            var args = new List<string> { "push", "--porcelain" };
            if (setUpstream) args.Add("--set-upstream");
            if (followTags) args.Add("--follow-tags");
            if (expectedRemoteTip is not null)
            {
                // Pin the lease to the ref value displayed when opening the dialog, even if an automatic fetch intervenes.
                if (expectedRemoteTip.Length is not (40 or 64) || !expectedRemoteTip.All(char.IsAsciiHexDigit))
                    throw new ArgumentException(L.Text("带保护的强制推送需要已获取的远程提交。"));
                args.Add($"--force-with-lease={destination}:{expectedRemoteTip}");
            }
            args.AddRange(["--", remote, $"{source}:{destination}"]);
            await ReadAsync(args, cancellationToken).ConfigureAwait(false);
        }, cancellationToken, allowBare: true);

    public Task PullBranchAsync(string currentBranch, string remote, string remoteBranch, PullStrategy strategy,
        CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var source = await RemoteBranchRefAsync(remote, remoteBranch, cancellationToken).ConfigureAwait(false);
            var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
            if (status.Detached || status.Branch != currentBranch)
                throw new InvalidOperationException(L.Text("当前分支已经改变。请重新选择拉取目标。"));
            var args = new List<string> { "pull", "--no-edit" };
            args.AddRange(strategy switch
            {
                PullStrategy.FastForwardOnly => ["--no-rebase", "--ff-only"],
                PullStrategy.Merge => ["--no-rebase", "--ff"],
                PullStrategy.Rebase => ["--rebase", "--ff"],
                _ => throw new ArgumentOutOfRangeException(nameof(strategy))
            });
            args.AddRange(["--", remote, source]);
            await ReadAsync(args, cancellationToken).ConfigureAwait(false);
            RecordSuccessfulFetch();
        }, cancellationToken);

    private async Task<string> RemoteBranchRefAsync(string remote, string branch, CancellationToken token)
    {
        if (!Lines(await ReadAsync(["remote"], token).ConfigureAwait(false)).Contains(remote, StringComparer.Ordinal))
            throw new ArgumentException(L.Text("请选择此仓库中已配置的远程。"));
        var destination = "refs/heads/" + RefArgument(branch);
        await ReadAsync(["check-ref-format", destination], token).ConfigureAwait(false);
        return destination;
    }

    public Task SetUpstreamAsync(string localBranch, string? upstream, CancellationToken cancellationToken = default)
        => CommandAsync(upstream is null ? ["branch", "--unset-upstream", RefArgument(localBranch)] :
            ["branch", "--set-upstream-to=" + RefArgument(upstream), RefArgument(localBranch)], cancellationToken);
}
