namespace FluentGit.Core;

public enum HistoryResetMode { Soft, Mixed, Hard }
public enum BisectMark { Good, Bad, Skip }
public sealed record BisectState(string CurrentHash, string Log);

public sealed partial class GitRepository
{
    public async Task<string> ResolveCommitAsync(string revision, CancellationToken token = default)
        => (await ReadAsync(["rev-parse", "--verify", RefArgument(revision) + "^{commit}"], token).ConfigureAwait(false)).Trim();

    public Task ResetToAsync(string revision, HistoryResetMode mode, CancellationToken token = default)
    {
        var option = mode switch { HistoryResetMode.Soft => "--soft", HistoryResetMode.Mixed => "--mixed",
            HistoryResetMode.Hard => "--hard", _ => throw new ArgumentOutOfRangeException(nameof(mode)) };
        return WriteAsync(async () =>
        {
            RequireWorkingTree();
            var hash = await ResolveCommitAsync(revision, token).ConfigureAwait(false);
            await ReadAsync(["reset", option, hash], token).ConfigureAwait(false);
        }, token);
    }

    public bool IsBisecting => File.Exists(Path.Combine(_gitDirectory, "BISECT_START"));

    public async Task<BisectState?> BisectStateAsync(CancellationToken token = default)
    {
        if (!IsBisecting) return null;
        var head = ResolveCommitAsync("HEAD", token);
        var log = ReadAsync(["bisect", "log"], token);
        await Task.WhenAll(head, log).ConfigureAwait(false);
        return new(head.Result, log.Result);
    }

    public Task StartBisectAsync(string good, string bad, CancellationToken token = default)
        => WriteAsync(async () =>
        {
            RequireWorkingTree();
            if (IsBisecting) throw new InvalidOperationException(L.Text("二分查找已开始。"));
            var hashes = await Task.WhenAll(ResolveCommitAsync(good, token), ResolveCommitAsync(bad, token)).ConfigureAwait(false);
            if (hashes[0] == hashes[1]) throw new ArgumentException(L.Text("正常与异常版本必须不同。"));
            await ReadAsync(["bisect", "start", hashes[1], hashes[0], "--"], token).ConfigureAwait(false);
        }, token);

    public async Task<string> MarkBisectAsync(BisectMark mark, string expectedHead, CancellationToken token = default)
    {
        var result = "";
        var action = mark switch { BisectMark.Good => "good", BisectMark.Bad => "bad", BisectMark.Skip => "skip",
            _ => throw new ArgumentOutOfRangeException(nameof(mark)) };
        await WriteAsync(async () =>
        {
            if (!IsBisecting || await ResolveCommitAsync("HEAD", token).ConfigureAwait(false) != expectedHead)
                throw new InvalidOperationException(L.Text("待测试版本已经改变，请重新查看当前提交。"));
            var response = await GitProcess.RunAsync(Root, ["bisect", action, RefArgument(expectedHead)], token).ConfigureAwait(false);
            // Git returns 2 if skipped commits leave multiple possible first-bad candidates.
            if (response.ExitCode != 2) response.EnsureSuccess();
            result = (response.Output + response.Error).Trim();
        }, token).ConfigureAwait(false);
        return result;
    }

    public Task EndBisectAsync(CancellationToken token = default) => CommandAsync(["bisect", "reset"], token);

    public async Task<IReadOnlyList<CommitFile>> StashFilesAsync(string revision, CancellationToken token = default)
    {
        if (!IsBare)
            return ParseNameStatus(await ReadAsync(["stash", "show", "--include-untracked", "--find-renames", "--name-status", "-z",
                RefArgument(revision)], token).ConfigureAwait(false));
        var tracked = await CommitFilesAsync(revision, token).ConfigureAwait(false);
        var untracked = await GitProcess.RunAsync(Root, ["rev-parse", "--verify", "--quiet", RefArgument(revision) + "^3"], token).ConfigureAwait(false);
        if (untracked.ExitCode == 1) return tracked;
        var extras = await CommitFilesAsync(untracked.EnsureSuccess().Trim(), token).ConfigureAwait(false);
        return tracked.Concat(extras).DistinctBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    public async Task<string> StashFileRevisionAsync(string revision, string path, CancellationToken token = default)
    {
        var commit = await ResolveCommitAsync(revision, token).ConfigureAwait(false);
        var found = await GitProcess.RunAsync(Root, ["rev-parse", "--verify", "--quiet", $"{commit}^3:{path}"], token).ConfigureAwait(false);
        return found.ExitCode == 0 ? commit + "^3" : commit;
    }
}
