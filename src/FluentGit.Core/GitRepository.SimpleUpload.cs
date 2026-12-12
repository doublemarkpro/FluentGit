namespace FluentGit.Core;

public sealed record SimpleVersion(string Hash, string Subject);

public sealed class SimpleUpload
{
    internal SimpleUpload(string remote, string endpoint, string branch, string destination, string head,
        string? previous, IReadOnlyList<SimpleVersion> commits)
    {
        Remote = remote; Endpoint = endpoint; Branch = branch; Destination = destination;
        Head = head; Previous = previous; Commits = commits;
    }

    public string Remote { get; }
    public string Branch { get; }
    public string Destination { get; }
    public IReadOnlyList<SimpleVersion> Commits { get; }
    internal string Head { get; }
    internal string? Previous { get; }
    public bool CreatesBranch => Previous == null;
    internal string Endpoint { get; }
    public string DisplayAddress => Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) && !uri.IsFile
        ? uri.GetComponents(UriComponents.HostAndPort | UriComponents.Path, UriFormat.SafeUnescaped)
        : Endpoint.Split('?', '#')[0];
}

public sealed partial class GitRepository
{
    // Use the local remote-tracking ref only. Browsing history must work offline.
    public async Task<IReadOnlySet<string>?> LocalVersionsAsync(RepositorySnapshot state, string? remote, CancellationToken token = default)
    {
        var branch = state.Branches.FirstOrDefault(b => b.Current);
        if (remote == null || branch == null) return null;
        string name = remote + "/" + UploadBranch(state, remote);
        var tracking = state.Branches.FirstOrDefault(b => b.Remote && b.Name == name);
        if (tracking == null) return null;
        var pending = await ReadAsync(["rev-list", branch.Hash, "^" + tracking.Hash, "--"], token).ConfigureAwait(false);
        return Lines(pending).ToHashSet(StringComparer.Ordinal);
    }

    public static string UploadBranch(RepositorySnapshot state, string remote)
    {
        var branch = state.Branches.FirstOrDefault(b => b.Current);
        return branch?.UpstreamRemote == remote && branch.UpstreamBranch.Length > 0 ? branch.UpstreamBranch : state.Branch;
    }

    private async Task<(string Endpoint, string? Tip)> SimpleRemoteAsync(string remote, string destination, CancellationToken token)
    {
        string reference = await RemoteBranchRefAsync(remote, destination, token).ConfigureAwait(false);
        // Simple mode shows remote/branch. A custom refspec may assign that very ref
        // to a different branch. Never overwrite or track an ambiguous destination.
        var fetch = await GitProcess.RunAsync(Root, ["config", "--get-all", $"remote.{remote}.fetch"], token).ConfigureAwait(false);
        var specs = Lines(fetch.Output);
        var mapping = specs.Length == 1 ? specs[0].TrimStart('+') : "";
        if (fetch.ExitCode != 0 || (mapping != $"refs/heads/*:refs/remotes/{remote}/*" &&
            mapping != $"{reference}:refs/remotes/{remote}/{destination}"))
            throw new InvalidOperationException(L.Text("此远程使用自定义分支映射，请切换到专业模式检查同步目标。"));
        var urls = Lines(await ReadAsync(["remote", "get-url", "--push", "--all", remote], token).ConfigureAwait(false));
        var mirror = await GitProcess.RunAsync(Root, ["config", "--bool", "--get", $"remote.{remote}.mirror"], token).ConfigureAwait(false);
        if (urls.Length != 1 || urls[0] != await RemoteUrlAsync(remote, token).ConfigureAwait(false) ||
            (mirror.ExitCode != 1 && mirror.EnsureSuccess().Trim() != "false"))
            throw new InvalidOperationException(L.Text("此远程有多个地址、单独的推送地址或镜像设置，请在专业模式中上传。"));
        var rows = Lines(await ReadAsync(["ls-remote", "--heads", "--", remote, reference], token).ConfigureAwait(false));
        string? tip = rows.Select(r => r.Split('\t')).FirstOrDefault(parts => parts.Length == 2 && parts[1] == reference)?[0];
        return (urls[0], tip);
    }

    public async Task<SimpleUpload> ReviewUploadAsync(RepositorySnapshot state, string remote, CancellationToken token = default)
    {
        RequireWorkingTree();
        await CheckSimpleBranchAsync(state, token).ConfigureAwait(false);
        var head = state.Branches.FirstOrDefault(b => b.Current)?.Hash ?? throw new InvalidOperationException(L.Text("请先保存一个版本。"));
        var destination = UploadBranch(state, remote);
        var (endpoint, tip) = await SimpleRemoteAsync(remote, destination, token).ConfigureAwait(false);
        if (tip != null && (await GitProcess.RunAsync(Root, ["merge-base", "--is-ancestor", tip, head], token).ConfigureAwait(false)).ExitCode != 0)
            throw new InvalidOperationException(L.Text("远程有本机尚未接收的版本。请先点「同步版本」检查。本机版本已保留。"));
        var commits = await UniqueVersionsAsync(head, tip, token).ConfigureAwait(false);
        return new(remote, endpoint, state.Branch, destination, head, tip, commits);
    }

    public Task UploadVersionsAsync(SimpleUpload review, CancellationToken token = default)
        => WriteAsync(async () =>
        {
            var snapshot = await SnapshotAsync(token).ConfigureAwait(false);
            if (snapshot.Detached || snapshot.Operation != null || IsBisecting ||
                snapshot.Branch != review.Branch || snapshot.Branches.FirstOrDefault(b => b.Current)?.Hash != review.Head ||
                UploadBranch(snapshot, review.Remote) != review.Destination ||
                await SimpleRemoteAsync(review.Remote, review.Destination, token).ConfigureAwait(false) != (review.Endpoint, review.Previous))
                throw new InvalidOperationException(L.Text("上传内容或远程目标已改变，请重新检查待上传版本。"));
            if (review.Commits.Count == 0) return;
            // Push only the reviewed object. A concurrent local commit must never be included.
            var target = "refs/heads/" + review.Destination;
            await ReadAsync(["push", "--porcelain", "--no-follow-tags", "--recurse-submodules=no",
                "--", review.Remote, review.Head + ":" + target], token).ConfigureAwait(false);
            if (snapshot.Branches.Single(b => b.Current).Upstream.Length == 0)
            {
                // Some remotes have a narrow fetch refspec. Tracking is optional after a successful push.
                await GitProcess.RunAsync(Root, ["branch", "--set-upstream-to=refs/remotes/" + review.Remote + "/" + review.Destination,
                    "--", review.Branch], CancellationToken.None).ConfigureAwait(false);
            }
        }, token);
}
