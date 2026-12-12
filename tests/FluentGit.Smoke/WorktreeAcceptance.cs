using System.Diagnostics;
using FluentGit.Core;

internal static class WorktreeAcceptance
{
    internal static async Task RunAsync(string scratch)
    {
        var area = Directory.CreateDirectory(Path.Combine(scratch, "工作树 sync")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(area, "primary"));
        await CommitAsync(repo, "base");
        var origin = Path.Combine(area, "remote.git");
        await RunAsync(area, "git", "init", "--bare", origin);
        var bare = await GitRepository.OpenAsync(origin);
        var unborn = await bare.SnapshotAsync();
        Check(bare.IsBare && !unborn.HasHead && unborn.Changes.Count == 0, "open an empty bare repository");
        await repo.AddRemoteAsync("lab", origin);
        await repo.PushBranchAsync("main", "lab", "published", setUpstream: true);
        await RunAsync(origin, "git", "symbolic-ref", "HEAD", "refs/heads/published");
        var peer = await GitRepository.CloneAsync(origin, Path.Combine(area, "peer"));
        var bareState = await bare.SnapshotAsync();
        Check(bareState.HasHead && bareState.Branch == "published" && (await bare.HistoryAsync()).Count == 1 &&
            (await bare.FilesAtAsync("HEAD")).Contains("base") && (await bare.WorktreesAsync()).Single().Bare, "bare history, tree, refs and worktree inventory");
        await RejectAsync(() => bare.StageAsync(["HEAD"])); await RejectAsync(() => bare.CommitAsync("blocked"));
        await RejectAsync(() => bare.CheckoutAsync("published")); await RejectAsync(() => bare.PullBranchAsync("published", "origin", "published", PullStrategy.Merge));
        var bareLinked = Path.Combine(area, "from bare");
        await bare.CreateWorktreeAsync(bareLinked, "refs/heads/published", WorktreeMode.ExistingBranch);
        var editable = await GitRepository.OpenAsync(bareLinked);
        Check(!editable.IsBare && (await editable.SnapshotAsync()).Branch == "published", "create an editable linked worktree from bare");
        await bare.RemoveWorktreeAsync(await BranchWorktreeAsync(bare, "published"));
        Check(!Directory.Exists(bareLinked) && (await bare.WorktreesAsync()).Single().Bare, "remove worktree while bare repository stays intact");
        var local = (await repo.SnapshotAsync()).Branches.Single(b => b.Current);
        Check(local.UpstreamRemote == "lab" && local.UpstreamBranch == "published" && local.Ahead == 0, "selected remote, target branch and upstream");

        var linkedPath = Path.Combine(area, "linked 一");
        await repo.CreateWorktreeAsync(linkedPath, "refs/remotes/lab/published", WorktreeMode.NewBranch, "test/work");
        var linked = await GitRepository.OpenAsync(linkedPath);
        var tracking = (await linked.SnapshotAsync()).Branches.Single(b => b.Current);
        Check(tracking.Name == "test/work" && tracking.Upstream == "lab/published", "linked worktree tracks a remote branch");
        var trees = await repo.WorktreesAsync();
        var work = trees.Single(t => t.Branch == "test/work");
        Check(trees.Single(t => t.Main).Current && !work.Main && !work.Current && (await linked.WorktreesAsync()).Single(t => t.Current).Path == linkedPath, "worktree inventory from main and linked directories");
        await RejectAsync(() => linked.RemoveWorktreeAsync((trees.Single(t => t.Main))));
        var untracked = Path.Combine(work.Path, "keep");
        await File.WriteAllTextAsync(untracked, "preserve");
        await RejectAsync(() => repo.RemoveWorktreeAsync(work));
        Check(File.Exists(untracked), "Git protects dirty worktree contents");
        await linked.DiscardAsync(await linked.ReviewDiscardAsync((await linked.SnapshotAsync()).Changes.Single()));
        await RunAsync(repo.Root, "git", "worktree", "lock", "--reason", "test lock", linkedPath);
        var locked = await BranchWorktreeAsync(repo, "test/work");
        await RejectAsync(() => repo.RemoveWorktreeAsync(locked));
        await RunAsync(repo.Root, "git", "worktree", "unlock", linkedPath);
        await repo.RemoveWorktreeAsync(await BranchWorktreeAsync(repo, "test/work"));
        await repo.CreateWorktreeAsync(linkedPath, "refs/heads/test/work", WorktreeMode.ExistingBranch);
        Check((await (await GitRepository.OpenAsync(linkedPath)).SnapshotAsync()).Branch == "test/work", "existing local branch worktree");
        await repo.RemoveWorktreeAsync(await BranchWorktreeAsync(repo, "test/work"));
        await repo.CreateWorktreeAsync(linkedPath, local.Hash, WorktreeMode.Detached);
        var detached = (await repo.WorktreesAsync()).Single(t => t.Branch is null);
        Check(detached.Head == local.Hash && Directory.Exists(detached.Path), "detached worktree from commit");
        await repo.RemoveWorktreeAsync(detached);

        await CommitAsync(repo, "local");
        await CommitAsync(peer, "remote");
        await peer.PushBranchAsync("published", "origin", "published");
        await repo.FetchAsync("lab");
        local = (await repo.SnapshotAsync()).Branches.Single(b => b.Current);
        Check(local.Ahead == 1 && local.Behind == 1, "ahead and behind from fetched upstream");
        await RejectAsync(() => repo.PullBranchAsync("main", "lab", "published", PullStrategy.FastForwardOnly));
        await repo.PullBranchAsync("main", "lab", "published", PullStrategy.Rebase);
        local = (await repo.SnapshotAsync()).Branches.Single(b => b.Current);
        Check(local.Ahead == 1 && local.Behind == 0, "pull selected remote branch using rebase");
        var staleTip = (await repo.SnapshotAsync()).Branches.Single(b => b.Name == "lab/published").Hash;
        await repo.PushBranchAsync("main", "lab", "published");
        await peer.PullBranchAsync("published", "origin", "published", PullStrategy.FastForwardOnly);
        await CommitAsync(peer, "parallel");
        await peer.PushBranchAsync("published", "origin", "published");
        await repo.FetchAsync("lab");
        await RejectAsync(() => repo.PushBranchAsync("main", "lab", "published", expectedRemoteTip: staleTip));
        Check(File.Exists(Path.Combine(peer.Root, "parallel")), "stale force-with-lease rejected after intervening fetch");
        await CommitAsync(repo, "merge");
        await repo.PullBranchAsync("main", "lab", "published", PullStrategy.Merge);
        Check((await repo.HistoryAsync("HEAD", take: 1))[0].Parents.Count == 2, "merge pull preserves both parents");
        await RunAsync(repo.Root, "git", "tag", "-a", "v-test", "-m", "annotated tag");
        await repo.PushBranchAsync("main", "lab", "review", followTags: true);
        var reviewTip = (await repo.SnapshotAsync()).Branches.Single(b => b.Name == "lab/review").Hash;
        await repo.CreateBranchAsync("rewrite", "HEAD~1");
        await RejectAsync(() => repo.PushBranchAsync("rewrite", "lab", "review"));
        await repo.PushBranchAsync("rewrite", "lab", "review", expectedRemoteTip: reviewTip);
        var bareReview = (await bare.SnapshotAsync()).Branches.Single(b => b.Name == "review").Hash;
        Check(bareReview != reviewTip && (await bare.SnapshotAsync()).Tags.Contains("v-test"), "non-fast-forward guarded by explicit lease; annotated tags published");
        await repo.SetUpstreamAsync("main", null);
        await repo.SetUpstreamAsync("main", "refs/remotes/lab/published");
        await RunAsync(repo.Root, "git", "update-ref", "-d", "refs/remotes/lab/published");
        Check((await repo.SnapshotAsync()).Branches.Single(b => b.Current).UpstreamGone, "deleted upstream reported");
        await ActivityAsync(area);
        await ExtensionsAsync(area, repo, peer);
    }

    private static async Task ActivityAsync(string area)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(area, "activity"));
        async Task Add(string time, string name)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = repo.Root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "commit", "--allow-empty", "-m", time }) start.ArgumentList.Add(arg);
            start.Environment["GIT_AUTHOR_NAME"] = name; start.Environment["GIT_AUTHOR_EMAIL"] = name + "@example.invalid";
            start.Environment["GIT_AUTHOR_DATE"] = time; start.Environment["GIT_COMMITTER_DATE"] = time;
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync(); var output = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync(); await Task.WhenAll(error, output);
            if (process.ExitCode != 0) throw new Exception(error.Result);
        }
        await Add("2025-01-10T12:00:00Z", "Alice");     // Outside both display windows.
        await Add("2025-12-31T15:59:59Z", "Alice");     // Last second of December in UTC+8.
        await Add("2025-12-31T16:00:00Z", "Bob");
        await repo.CreateBranchAsync("topic");
        await Add("2026-01-04T15:59:59Z", "Alice");     // Sunday just before midnight.
        await Add("2026-01-04T16:00:00Z", "Bob");       // Monday at midnight.
        await Add("2026-01-05T16:00:00Z", "Alice");     // Following day, excluded.
        await repo.CheckoutAsync("topic");
        await Add("2026-01-02T08:10:00Z", "Bob");
        var zone = TimeZoneInfo.CreateCustomTimeZone("fixture UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var end = new DateOnly(2026, 1, 5);
        var months = await repo.ActivityAsync(ActivityPeriod.Month, asOf: end, zone: zone);
        var alice = months.Authors.Single(a => a.Name == "Alice");
        Check(months.Buckets.Count == 12 && months.Buckets[0].Start == new DateOnly(2025, 2, 1) &&
            months.Buckets[^2].Count() == 1 && months.Buckets[^1].End == end && months.Buckets[^1].Count() == 4 &&
            months.Buckets[^1].Count(alice) == 1 && months.Buckets.Sum(b => b.Count()) == 5, "month boundary, timezone, author totals and shared history deduplication");
        var weeks = await repo.ActivityAsync(ActivityPeriod.Week, "refs/heads/main", end, zone);
        Check(weeks.Buckets[^2].Start == new DateOnly(2025, 12, 29) && weeks.Buckets[^2].End == new DateOnly(2026, 1, 4) &&
            weeks.Buckets[^2].Count() == 3 && weeks.Buckets[^1].Start == end && weeks.Buckets[^1].Count() == 1 &&
            weeks.Buckets.Sum(b => b.Count()) == 4, "Monday week boundaries, zero buckets and branch filtering");
    }

    private static async Task<GitWorktree> BranchWorktreeAsync(GitRepository repo, string branch) =>
        (await repo.WorktreesAsync()).Single(t => t.Branch == branch);

    private static async Task ExtensionsAsync(string area, GitRepository source, GitRepository peer)
    {
        var super = await GitRepository.InitAsync(Path.Combine(area, "super"));
        await CommitAsync(super, "base");
        await super.AddSubmoduleAsync(peer.Root, "modules/one");
        await super.CommitAsync("add submodule");
        var subClone = await GitRepository.CloneAsync(super.Root, Path.Combine(area, "subclone"));
        Check((await subClone.SubmoduleLinksAsync()).Single() is { Name: "modules/one", Initialized: false }, "sidebar detects uninitialized submodule");
        await subClone.UpdateSubmodulesAsync();
        Check((await subClone.SubmodulesAsync()).Contains("modules/one") && File.Exists(Path.Combine(subClone.Root, "modules", "one", "parallel")),
            "submodule add, init/update and status");
        var child = (await subClone.SubmoduleLinksAsync()).Single();
        Check(child.Initialized && await (await GitRepository.OpenAsync(child.Path)).SuperprojectAsync() == subClone.Root,
            "submodule sidebar opens the module and finds its parent repository");

        if ((await CallAsync(source.Root, "git", "lfs", "version")).Code == 0)
        {
            await RunAsync(source.Root, "git", "lfs", "install", "--local", "--skip-repo");
            await source.TrackLfsAsync("*.asset");
            await CommitAsync(source, "clip.asset", ".gitattributes");
            Check((await source.LfsFilesAsync()).Contains("clip.asset") &&
                (await source.FileTextAsync("HEAD", "clip.asset")).StartsWith("version https://git-lfs.github.com/spec/v1"), "LFS tracking and committed pointer");
            await source.PushBranchAsync("main", "lab", "asset-transfer");
            await RunAsync(source.Root, "git", "lfs", "push", "lab", "main");
            var receiver = await GitRepository.CloneAsync(Path.Combine(area, "remote.git"), Path.Combine(area, "lfs-receiver"));
            await receiver.CheckoutAsync("asset-transfer");
            await RunAsync(receiver.Root, "git", "lfs", "install", "--local", "--skip-repo");
            await receiver.LfsPullAsync();
            Check(await File.ReadAllTextAsync(Path.Combine(receiver.Root, "clip.asset")) == "clip.asset\n", "LFS pull hydrates the file from a local bare remote");
        }
        else Console.WriteLine("SKIP Git LFS extension (not installed).");

        if ((await CallAsync(source.Root, "git", "flow", "version")).Code == 0)
        {
            var flow = await GitRepository.InitAsync(Path.Combine(area, "flow"));
            await CommitAsync(flow, "base");
            await flow.CreateBranchAsync("master");
            await flow.InitFlowAsync();
            await flow.RunFlowAsync("feature", true, "sample");
            await CommitAsync(flow, "feature");
            await flow.RunFlowAsync("feature", false, "sample");
            Check((await flow.SnapshotAsync()).Branch == "develop", "Git-flow feature start and finish");
            foreach (var (kind, version) in new[] { ("release", "1.0.0"), ("hotfix", "1.0.1") })
            {
                await flow.RunFlowAsync(kind, true, version);
                await CommitAsync(flow, version);
                await flow.RunFlowAsync(kind, false, version);
                var state = await flow.SnapshotAsync();
                Check(state.Tags.Contains(version) && !state.Branches.Any(b => b.Name == kind + "/" + version), $"Git-flow {kind} finish creates a version tag");
            }
        }
        else Console.WriteLine("SKIP Git-flow extension (not installed).");
        await SigningAsync(area, super);
    }

    private static async Task SigningAsync(string area, GitRepository repo)
    {
        var exec = (await RunAsync(repo.Root, "git", "--exec-path")).Trim();
        var gitRoot = Path.GetFullPath(Path.Combine(exec, "..", "..", ".."));
        var fromGit = Path.Combine(gitRoot, "usr", "bin", "gpg.exe");
        var gpg = File.Exists(fromGit) ? fromGit : "gpg";
        try { await RunAsync(repo.Root, gpg, "--version"); }
        catch (System.ComponentModel.Win32Exception) { Console.WriteLine("SKIP OpenPGP (no gpg executable)."); return; }
        var originalHome = Environment.GetEnvironmentVariable("GNUPGHOME");
        var isolated = Directory.CreateDirectory(Path.Combine(area, "keyring")).FullName;
        // The GnuPG bundled with Git for Windows is an MSYS program. Its environment uses POSIX paths.
        if (File.Exists(fromGit))
            isolated = (await RunAsync(repo.Root, Path.Combine(gitRoot, "usr", "bin", "cygpath.exe"), "-u", isolated)).Trim();
        Environment.SetEnvironmentVariable("GNUPGHOME", isolated);
        try
        {
            const string key = "test@example.invalid";
            await RunAsync(repo.Root, gpg, "--batch", "--pinentry-mode", "loopback", "--passphrase", "",
                "--quick-generate-key", "FluentGit Smoke <" + key + ">", "ed25519", "sign", "0");
            await RunAsync(repo.Root, "git", "config", "--local", "gpg.program", gpg.Replace('\\', '/'));
            await RunAsync(repo.Root, "git", "config", "--local", "user.signingkey", key);
            await repo.SetSigningAsync(true);
            await CommitAsync(repo, "signed");
            await RunAsync(repo.Root, "git", "verify-commit", "HEAD");
            Check(await repo.SigningAsync() == "true", "OpenPGP signed commit verified using temporary key");
        }
        finally
        {
            var conf = File.Exists(fromGit) ? Path.Combine(gitRoot, "usr", "bin", "gpgconf.exe") : "gpgconf";
            try { await CallAsync(repo.Root, conf, "--homedir", isolated, "--kill", "all"); }
            finally { Environment.SetEnvironmentVariable("GNUPGHOME", originalHome); }
        }
    }

    private static async Task CommitAsync(GitRepository repo, string file, params string[] extra)
    {
        await File.WriteAllTextAsync(Path.Combine(repo.Root, file), file + "\n");
        await repo.StageAsync(extra.Prepend(file)); await repo.CommitAsync(file);
    }
    private static async Task<string> RunAsync(string cwd, string executable, params string[] args)
    {
        var result = await CallAsync(cwd, executable, args);
        if (result.Code != 0) throw new Exception(executable + " " + args.FirstOrDefault() + ": " + result.Error);
        return result.Output;
    }
    private static async Task<(int Code, string Output, string Error)> CallAsync(string cwd, string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = cwd, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout, await stderr);
    }
    private static async Task RejectAsync(Func<Task> cmd)
    {
        try { await cmd(); }
        catch (Exception e) when (e is GitException or InvalidOperationException) { return; }
        throw new Exception("Expected Git to reject this action.");
    }
    private static void Check(bool passed, string label)
    {
        if (!passed) throw new Exception("FAIL " + label);
        Console.WriteLine("PASS " + label);
    }
}
