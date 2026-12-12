using FluentGit.Core;

internal static partial class Program
{
    private static async Task SimpleSyncAsync(string scratch)
    {
        var remote = Path.Combine(scratch, "版本中心.git");
        await CliAsync(scratch, "init", "-b", "main", "--bare", remote);
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "local sync"));
        await repo.AddRemoteAsync("origin", remote);
        async Task<SimpleSyncReview> Review() => await repo.CheckSyncAsync(await repo.SnapshotAsync(), "origin");
        var empty = await Review();
        Check(!empty.CanReceive && empty.Upload == null, "no changes offered when both branches are empty");
        await CommitFileAsync(repo, "old.txt", "initial");
        var original = await repo.ResolveCommitAsync("HEAD");
        var first = await Review();
        Check(first.NewRemoteBranch && first.Outgoing.Single().Hash == original && first.Upload != null, "review first upload explicitly");
        await repo.UploadVersionsAsync(first.Upload!);
        var peer = await GitRepository.CloneAsync(remote, Path.Combine(scratch, "sync-peer"));
        async Task Send(string file, string message)
        {
            await CommitFileAsync(peer, file, message);
            await peer.PushBranchAsync("main", "origin", "main");
        }
        var current = await Review();
        Check(!current.CanReceive && current.Outgoing.Count == 0 && current.Incoming.Count == 0, "matching versions");
        await Send("old.txt", "第二版");
        var pending = await Review();
        Check(pending.CanReceive && pending.Incoming.Single().Subject == "第二版" && pending.Outgoing.Count == 0 &&
            await repo.ResolveCommitAsync("HEAD") == original && File.ReadAllText(Path.Combine(repo.Root, "old.txt")) == "initial\n",
            "check downloads objects without changing the local version");
        await Send("new.txt", "third");
        await ExpectAsync<InvalidOperationException>(() => repo.ReceiveVersionsAsync(pending));
        Check(await repo.ResolveCommitAsync("HEAD") == original, "stale remote tip invalidates receive");
        pending = await Review();
        var extra = Path.Combine(repo.Root, "draft.txt");
        File.WriteAllText(extra, "unfinished");
        await ExpectAsync<InvalidOperationException>(() => repo.ReceiveVersionsAsync(pending));
        var dirty = await Review();
        Check(!dirty.CanReceive && dirty.Dirty && dirty.Incoming.Count == 2 && File.ReadAllText(extra) == "unfinished",
            "dirty worktree still previews remote versions but cannot receive");
        File.Delete(extra);
        await CliAsync(repo.Root, "config", "branch.main.mergeOptions", "--squash");
        await repo.ReceiveVersionsAsync(await Review());
        var latest = await repo.ResolveCommitAsync("HEAD");
        Check(latest == await peer.ResolveCommitAsync("HEAD") && (await Review()).Incoming.Count == 0,
            "fast-forward receives exact reviewed head even with mergeOptions=--squash");
        await CliAsync(repo.Root, "config", "--unset", "branch.main.mergeOptions");
        var copy = await repo.ReviewRecoveryAsync(original);
        Check(copy.Comparison.Files.Count == 2 && copy.Comparison.Files.Any(f => f.Path == "new.txt" && f.Status == "D"),
            "recovery preview compares current tree to target");
        File.WriteAllText(extra, "still editing");
        await ExpectAsync<InvalidOperationException>(() => repo.RecoverVersionAsync(copy, null));
        var other = Path.Combine(scratch, "恢复 副本");
        var separate = await repo.ReviewRecoveryAsync(original);
        Check(!separate.CanSwitch, "dirty repository may only recover into a separate folder");
        await ExpectAsync<InvalidOperationException>(() => repo.RecoverVersionAsync(separate, repo.Root));
        await ExpectAsync<InvalidOperationException>(() => repo.RecoverVersionAsync(separate, Path.Combine(repo.Root, "subdir")));
        await repo.RecoverVersionAsync(separate, other);
        var recovered = await GitRepository.OpenAsync(other);
        Check((await recovered.SnapshotAsync()).Branch == separate.Branch &&
            await recovered.ResolveCommitAsync("HEAD") == original && File.ReadAllText(extra) == "still editing" &&
            File.ReadAllText(Path.Combine(other, "old.txt")) == "initial\n" &&
            await repo.ResolveCommitAsync("HEAD") == latest, "separate recovery preserves original branch and local edits");
        File.Delete(extra);
        await repo.RecoverVersionAsync(copy, null);
        Check((await repo.SnapshotAsync()).Branch == copy.Branch && await repo.ResolveCommitAsync("main") == latest &&
            !File.Exists(Path.Combine(repo.Root, "new.txt")), "clean restore switches to a new branch and preserves main");
        var onRecovery = await repo.SnapshotAsync();
        File.WriteAllText(extra, "new edits on recovery");
        await ExpectAsync<InvalidOperationException>(() => repo.ReturnFromRecoveryAsync(onRecovery, "main"));
        await repo.StageAsync(["draft.txt"]);
        await repo.CommitAsync("saved work on recovery");
        var recoveredHead = await repo.ResolveCommitAsync("HEAD");
        await ExpectAsync<InvalidOperationException>(() => repo.ReturnFromRecoveryAsync(onRecovery, "main"));
        await repo.ReturnFromRecoveryAsync(await repo.SnapshotAsync(), "main");
        Check(await repo.ResolveCommitAsync(copy.Branch) == recoveredHead && await repo.ResolveCommitAsync("HEAD") == latest,
            "returning to the original branch retains work saved on the recovery branch");
        await CommitFileAsync(repo, "local.txt", "local change");
        await Send("other.txt", "other change");
        var split = await Review();
        Check(split.Diverged && split.Outgoing.Count == 1 && split.Incoming.Count == 1 && !split.CanReceive && split.Upload == null,
            "divergence reports both sides without push or merge");
        await ExpectAsync<InvalidOperationException>(() => repo.ReceiveVersionsAsync(split));
        await ExpectAsync<OperationCanceledException>(async () => await repo.CheckSyncAsync(await repo.SnapshotAsync(), "origin", new CancellationToken(true)));

        var clean = await GitRepository.InitAsync(Path.Combine(scratch, "newly-initialized"));
        await clean.AddRemoteAsync("origin", remote);
        Directory.CreateDirectory(Path.Combine(clean.Root, ".git/info"));
        var excludes = Path.Combine(clean.Root, ".git/info/exclude");
        var localIgnored = Path.Combine(clean.Root, "new.txt");
        File.WriteAllText(excludes, "new.txt\n");
        File.WriteAllText(localIgnored, "not tracked");
        var initial = await clean.CheckSyncAsync(await clean.SnapshotAsync(), "origin");
        await ExpectAsync<GitException>(() => clean.ReceiveVersionsAsync(initial));
        Check(File.ReadAllText(localIgnored) == "not tracked" && !(await clean.SnapshotAsync()).HasHead,
            "first receive cannot overwrite ignored files on an unborn branch");
        File.Delete(localIgnored);
        await clean.ReceiveVersionsAsync(initial);
        Check(await clean.ResolveCommitAsync("HEAD") == await peer.ResolveCommitAsync("HEAD"), "receive from an existing remote into an empty local repository");
        var protectedPath = Path.Combine(clean.Root, "output.bin");
        File.AppendAllText(excludes, "output.bin\n");
        File.WriteAllText(protectedPath, "ignored-local");
        await Send("output.bin", "remote file");
        var ignored = await clean.CheckSyncAsync(await clean.SnapshotAsync(), "origin");
        await ExpectAsync<GitException>(() => clean.ReceiveVersionsAsync(ignored));
        Check(File.ReadAllText(protectedPath) == "ignored-local", "fast-forward never overwrites ignored local artifacts");
        string previous = await clean.ResolveCommitAsync("refs/remotes/origin/main");
        await CliAsync(clean.Root, "config", "remote.origin.fetch", "+refs/heads/other:refs/remotes/origin/main");
        await Send("next.txt", "changed");
        await ExpectAsync<InvalidOperationException>(async () => await clean.CheckSyncAsync(await clean.SnapshotAsync(), "origin"));
        Check(await clean.ResolveCommitAsync("refs/remotes/origin/main") == previous,
            "simple sync refuses to overwrite custom remote branch mappings");
    }
}
