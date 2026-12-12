using FluentGit.Core;

internal static partial class Program
{
    private static async Task DashboardAsync(string scratch)
    {
        var folder = Path.Combine(scratch, "dashboard");
        var upstream = await GitRepository.InitAsync(Path.Combine(folder, "上游"));
        await upstream.FetchAsync();
        Check(await GitRepository.ReadDashboardAsync(upstream.Root) is
            { HasHead: false, Branch: "main", LastFetch: null, Error: null }, "dashboard does not invent fetch time in an empty repository");
        await CommitFileAsync(upstream, "shared", "base");
        var work = await GitRepository.CloneAsync(upstream.Root, Path.Combine(folder, "working copy"));
        Task<DashboardStatus> Read() => GitRepository.ReadDashboardAsync(work.Root);
        Check(await Read() is { Upstream: "origin/main", UpstreamMissing: false, Changes: 0, Ahead: 0, Behind: 0 },
            "dashboard recognizes a clean tracking branch");
        await CommitFileAsync(upstream, "shared", "new upstream");
        Check((await Read()).Behind == 0, "dashboard local refresh does not contact remote");
        await work.FetchAsync();
        var incoming = await Read();
        Check(incoming is { Ahead: 0, Behind: 1, LastFetch: not null }, "dashboard incoming changes and last successful fetch");
        await ExpectAsync<GitException>(() => work.FetchAsync("unavailable-remote"));
        File.WriteAllText(Path.Combine(work.Root, ".git", "FETCH_HEAD"), "");
        Check((await Read()).LastFetch == incoming.LastFetch, "failed fetch and empty FETCH_HEAD cannot advance dashboard timestamp");
        await CommitFileAsync(work, "shared", "new local");
        await ExpectAsync<GitException>(() => work.MergeAsync("origin/main"));
        var subdir = Directory.CreateDirectory(Path.Combine(work.Root, "new dir"));
        File.WriteAllText(Path.Combine(subdir.FullName, "untracked"), "work");
        var reads = await Task.WhenAll(Read(), GitRepository.ReadDashboardAsync(Path.Combine(folder, "missing")),
            GitRepository.ReadDashboardAsync(subdir.FullName), GitRepository.ReadDashboardAsync(upstream.Root));
        Check(reads[0] is { Ahead: 1, Behind: 1, Conflicts: 1, Changes: 1, Error: null } &&
            reads[1].Error != null && reads[2].Error != null && reads[3] is { Changes: 0, Error: null, Upstream: null },
            "dashboard separates diverged, conflicted, unavailable and clean repositories, rejects parent fallback");
        await work.AbortAsync();
        await CliAsync(work.Root, "update-ref", "-d", "refs/remotes/origin/main");
        Check(await Read() is { UpstreamMissing: true }, "dashboard distinguishes a missing upstream from a synchronized branch");
        await work.CreateWorktreeAsync(Path.Combine(folder, "linked"), "HEAD", WorktreeMode.Detached);
        var linked = await GitRepository.ReadDashboardAsync(Path.Combine(folder, "linked"));
        Check(linked.Detached && linked.LastFetch == incoming.LastFetch && linked.Changes == 0,
            "linked worktrees share fetch receipts but keep distinct status");
        await CliAsync(folder, "init", "--bare", "bare.git");
        Check(await GitRepository.ReadDashboardAsync(Path.Combine(folder, "bare.git")) is { Bare: true, Error: null },
            "dashboard accepts bare repositories");
        await ExpectAsync<OperationCanceledException>(() => GitRepository.ReadDashboardAsync(work.Root, new CancellationToken(true)));
    }
}
