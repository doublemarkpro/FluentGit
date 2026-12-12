using FluentGit.Core;

internal static partial class Program
{
    private static async Task BatchFetchAsync(string scratch)
    {
        var folder = Path.Combine(scratch, "batch fetch");
        var remote = await GitRepository.InitAsync(Path.Combine(folder, "远程"));
        await CommitFileAsync(remote, "sample", "one");
        var first = await GitRepository.CloneAsync(remote.Root, Path.Combine(folder, "first"));
        var untouched = await GitRepository.CloneAsync(remote.Root, Path.Combine(folder, "second"));
        string original = await first.ResolveCommitAsync("HEAD");
        await CommitFileAsync(remote, "sample", "two");
        await remote.CreateTagAsync("not-fetched");
        await remote.CreateBranchAsync("work/next");
        string incoming = await remote.ResolveCommitAsync("HEAD");
        var linked = Path.Combine(folder, "other tree");
        await first.CreateWorktreeAsync(linked, "HEAD", WorktreeMode.Detached);
        await CliAsync(first.Root, "config", "fetch.prune", "true");
        await CliAsync(first.Root, "config", "fetch.pruneTags", "true");
        await CliAsync(first.Root, "update-ref", "refs/remotes/origin/old", original);
        string file = Path.Combine(first.Root, "sample");
        await File.WriteAllTextAsync(file, "staged");
        await first.StageAsync(["sample"]);
        await File.WriteAllTextAsync(file, "unsaved");
        string fetchHead = Path.Combine(first.Root, ".git", "FETCH_HEAD");
        await File.WriteAllTextAsync(fetchHead, "preserve");
        string index = Path.Combine(first.Root, ".git", "index");
        var indexBefore = await File.ReadAllBytesAsync(index);
        var offline = await GitRepository.InitAsync(Path.Combine(folder, "offline"));
        await offline.AddRemoteAsync("missing", Path.Combine(folder, "no upstream"));
        string subdir = Directory.CreateDirectory(Path.Combine(first.Root, "subdir")).FullName;
        var review = await GitRepository.ReviewBatchFetchAsync([first.Root, linked, first.Root, untouched.Root,
            remote.Root, offline.Root, subdir, Path.Combine(folder, "missing")]);
        var origin = review.Single(t => t.Root == first.Root);
        Check(origin is { Remote: "origin", Error: null, Branch: "*", Worktrees: 2 }
            && review.Count == 6 && review.Count(t => t.Error != null) == 3
            && await first.ResolveCommitAsync("origin/main") == original,
            "batch review is local, merges shared worktrees and excludes missing, nested or unconfigured repositories");
        var canceled = await GitRepository.FetchBatchAsync([origin], token: new CancellationToken(true));
        Check(canceled.Single().Canceled && (await GitRepository.ReadDashboardAsync(first.Root)).LastFetch == null,
            "batch stop skips pending fetches");
        var jobs = await GitRepository.FetchBatchAsync([review.Single(t => t.Root == offline.Root), origin]);
        Check(jobs[0].Error != null && jobs[1] is { Canceled: false, Error: null }
            && await first.ResolveCommitAsync("origin/main") == incoming && await first.ResolveCommitAsync("origin/work/next") == incoming
            && await untouched.ResolveCommitAsync("origin/main") == original
            && await GitRepository.ReadDashboardAsync(first.Root) is { Behind: 1, LastFetch: not null }
            && (await GitRepository.ReadDashboardAsync(offline.Root)).LastFetch == null,
            "batch updates selected remote branches, isolates failures and only records successful fetches");
        var indexAfter = await File.ReadAllBytesAsync(index);
        Check(await first.ResolveCommitAsync("HEAD") == original && await first.ResolveCommitAsync("origin/old") == original
            && await File.ReadAllTextAsync(file) == "unsaved" && await File.ReadAllTextAsync(fetchHead) == "preserve"
            && indexBefore.SequenceEqual(indexAfter) && (await first.SnapshotAsync()).Tags.Count == 0,
            "batch ignores prune options and preserves local branch, edits, index, FETCH_HEAD and tags");

        var second = review.Single(t => t.Root == untouched.Root);
        await untouched.SetRemoteUrlAsync("origin", first.Root);
        Check((await GitRepository.FetchBatchAsync([second])).Single().Error != null &&
            (await GitRepository.ReadDashboardAsync(untouched.Root)).LastFetch == null,
            "batch revalidates the selected endpoint before fetching");
        await untouched.SetRemoteUrlAsync("origin", remote.Root);
        await CliAsync(untouched.Root, "config", "remote.origin.fetch", "+refs/heads/*:refs/heads/*");
        Check((await GitRepository.ReviewBatchFetchAsync([untouched.Root])).Single().Error != null &&
            (await GitRepository.FetchBatchAsync([second])).Single().Error != null && await untouched.ResolveCommitAsync("main") == original,
            "batch rejects unsafe mappings at review and after confirmation");

        await CliAsync(untouched.Root, "branch", "--unset-upstream");
        await CliAsync(untouched.Root, "config", "remote.origin.fetch", "+refs/heads/main:refs/remotes/origin/main");
        await untouched.AddRemoteAsync("backup", remote.Root);
        var multiple = await GitRepository.ReviewBatchFetchAsync([untouched.Root]);
        Check(multiple.Count == 2 && multiple.All(t => t.Error == null) &&
            (await GitRepository.FetchBatchAsync([multiple.Single(t => t.Remote == "origin")])).Single().Error == null &&
            (await untouched.SnapshotAsync()).Branches.Count(b => b.Remote) == 1 &&
            await untouched.ResolveCommitAsync("origin/main") == incoming,
            "batch supports separate remote selection without upstream and respects a single-branch clone");
        await untouched.SetRemoteUrlAsync("origin", "https://user:secret@example.invalid/sample?token=hidden");
        var address = (await GitRepository.ReviewBatchFetchAsync([untouched.Root])).Single(t => t.Remote == "origin");
        Check(address.Error == null && address.Address.Contains("example.invalid") && !address.Address.Contains("secret") &&
            !address.Address.Contains("hidden"), "batch preview omits credentials and query strings");
        await ExpectAsync<OperationCanceledException>(() => GitRepository.ReviewBatchFetchAsync([first.Root], new CancellationToken(true)));
    }
}
