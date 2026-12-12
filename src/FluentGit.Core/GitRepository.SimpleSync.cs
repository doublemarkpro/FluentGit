namespace FluentGit.Core;

public sealed class SimpleSyncReview
{
    internal SimpleSyncReview(GitRepository owner, RepositorySnapshot state, string remote, string destination,
        string endpoint, string? local, string? tip, IReadOnlyList<SimpleVersion> incoming, IReadOnlyList<SimpleVersion> outgoing)
    {
        Owner = owner;
        State = state;
        Remote = remote;
        Destination = destination;
        Endpoint = endpoint;
        Local = local;
        Tip = tip;
        Incoming = incoming;
        Outgoing = outgoing;
    }

    internal GitRepository Owner { get; }
    internal RepositorySnapshot State { get; }
    internal string Endpoint { get; }
    internal string? Local { get; }
    internal string? Tip { get; }
    public string Remote { get; }
    public string Destination { get; }
    public string Branch => State.Branch;
    public bool NewRemoteBranch => Tip == null && Local != null;
    public IReadOnlyList<SimpleVersion> Incoming { get; }
    public IReadOnlyList<SimpleVersion> Outgoing { get; }
    public bool Diverged => Incoming.Count > 0 && Outgoing.Count > 0;
    public bool Dirty => State.Changes.Count > 0;
    public bool CanReceive => Incoming.Count > 0 && !Diverged && !Dirty;
    public SimpleUpload? Upload => Local != null && Outgoing.Count > 0 && Incoming.Count == 0
        ? new(Remote, Endpoint, Branch, Destination, Local, Tip, Outgoing) : null;
}

public sealed partial class GitRepository
{
    private static InvalidOperationException SyncChanged() =>
        new(L.Text("分支、工作区或远程版本已变化，请重新检查同步。"));

    private async Task<IReadOnlyList<SimpleVersion>> UniqueVersionsAsync(string? tip, string? exclude, CancellationToken token)
    {
        if (tip == null || tip == exclude) return [];
        var args = new List<string> { "log", "--topo-order", "-z", "--format=%H%x00%s", tip };
        if (exclude != null) args.Add("^" + exclude);
        args.Add("--");
        var fields = Fields(await ReadAsync(args, token).ConfigureAwait(false));
        var commits = new List<SimpleVersion>(fields.Length / 2);
        for (int i = 0; i < fields.Length; i += 2) commits.Add(new(fields[i], fields[i + 1]));
        return commits.AsReadOnly();
    }

    // Fetch the chosen branch only. Never merge as a side effect of checking.
    public async Task<SimpleSyncReview> CheckSyncAsync(RepositorySnapshot state, string remote, CancellationToken token = default)
    {
        SimpleSyncReview? result = null;
        await WriteAsync(async () =>
        {
            await CheckSimpleBranchAsync(state, token).ConfigureAwait(false);
            var destination = UploadBranch(state, remote);
            var (url, tip) = await SimpleRemoteAsync(remote, destination, token).ConfigureAwait(false);
            if (tip != null)
            {
                var tracking = $"refs/remotes/{remote}/{destination}";
                await ReadAsync(["check-ref-format", tracking], token).ConfigureAwait(false);
                var sym = await GitProcess.RunAsync(Root, ["symbolic-ref", "-q", tracking], token).ConfigureAwait(false);
                if (sym.ExitCode != 1) throw SyncChanged();
                await ReadAsync(["fetch", "--no-tags", "--no-recurse-submodules", "--no-prune", "--no-write-fetch-head",
                    "--refmap=", "--", remote, $"+refs/heads/{destination}:{tracking}"], token).ConfigureAwait(false);
                if (await ResolveCommitAsync(tracking, token).ConfigureAwait(false) != tip) throw SyncChanged();
                RecordSuccessfulFetch();
            }
            var fresh = await SnapshotAsync(token).ConfigureAwait(false);
            var local = fresh.Branches.FirstOrDefault(b => b.Current)?.Hash;
            if (fresh.Detached || fresh.Operation != null || fresh.Changes.Any(f => f.Conflict) || IsBisecting ||
                fresh.Branch != state.Branch || UploadBranch(fresh, remote) != destination ||
                local != state.Branches.FirstOrDefault(b => b.Current)?.Hash ||
                fresh.HasHead != (local != null) || await RemoteUrlAsync(remote, token).ConfigureAwait(false) != url)
                throw SyncChanged();
            var incoming = await UniqueVersionsAsync(tip, local, token).ConfigureAwait(false);
            var outgoing = await UniqueVersionsAsync(local, tip, token).ConfigureAwait(false);
            result = new(this, fresh, remote, destination, url, local, tip, incoming, outgoing);
        }, token).ConfigureAwait(false);
        return result!;
    }

    public Task ReceiveVersionsAsync(SimpleSyncReview review, CancellationToken token = default) =>
        WriteAsync(async () =>
        {
            if (review.Owner != this || !review.CanReceive || review.Tip is not string tip) throw SyncChanged();
            if (await SimpleRemoteAsync(review.Remote, review.Destination, token).ConfigureAwait(false) != (review.Endpoint, tip))
                throw SyncChanged();
            var fresh = await SnapshotAsync(token).ConfigureAwait(false);
            if (UploadBranch(fresh, review.Remote) != review.Destination || fresh.HasHead != (review.Local != null) ||
                fresh.Changes.Count != 0 || fresh.Branches.FirstOrDefault(b => b.Current)?.Hash != review.Local)
                throw SyncChanged();
            await CheckSimpleBranchAsync(review.State, token).ConfigureAwait(false);
            // Don't cancel a checkout half way through. The reviewed object ID, not FETCH_HEAD, is the target.
            token.ThrowIfCancellationRequested();
            // On an unborn branch 'merge' ignores --no-overwrite-ignore. A non-forced
            // switch creates the branch and protects ignored files even on first use.
            if (review.Local == null)
                await ReadAsync(["switch", "--no-overwrite-ignore", "--no-recurse-submodules", "--no-track",
                    "-c", review.Branch, tip], CancellationToken.None).ConfigureAwait(false);
            else
                await ReadAsync(["-c", "submodule.recurse=false", "merge", "--ff-only", "--no-overwrite-ignore",
                    "--no-squash", "--no-autostash", "--no-edit", tip], CancellationToken.None).ConfigureAwait(false);
            if (await ResolveCommitAsync("HEAD").ConfigureAwait(false) != tip ||
                (await ReadAsync(["symbolic-ref", "-q", "HEAD"], CancellationToken.None).ConfigureAwait(false)).TrimEnd()
                    != "refs/heads/" + review.Branch) throw SyncChanged();
            if (fresh.Branches.FirstOrDefault(b => b.Current)?.Upstream is null or "")
                await GitProcess.RunAsync(Root, ["branch", $"--set-upstream-to=refs/remotes/{review.Remote}/{review.Destination}",
                    "--", review.Branch], CancellationToken.None).ConfigureAwait(false);
        }, token);
}
