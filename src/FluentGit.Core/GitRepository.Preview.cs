namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public async Task<bool> HasCommitConflictsAsync(string revision, bool revert, CancellationToken token = default)
    {
        var commit = await ResolveCommitAsync(revision, token).ConfigureAwait(false);
        var parents = (await ReadAsync(["rev-list", "--parents", "-n", "1", commit], token).ConfigureAwait(false)).Trim().Split(' ');
        if (parents.Length > 2) throw new InvalidOperationException(L.Text("合并提交需要指定主线父提交。"));
        string parent;
        if (parents.Length == 2) parent = parents[1];
        else
        {
            var tree = (await ReadAsync(["hash-object", "-t", "tree", "-w", "--stdin"], token, "").ConfigureAwait(false)).Trim();
            parent = (await ReadAsync(["-c", "user.name=FluentGit", "-c", "user.email=preview@invalid", "commit-tree", tree, "-m", "Empty tree for comparison"], token).ConfigureAwait(false)).Trim();
        }
        var result = await GitProcess.RunAsync(Root, ["merge-tree", "--write-tree", "--merge-base=" + (revert ? commit : parent),
            "HEAD", revert ? parent : commit], token).ConfigureAwait(false);
        if (result.ExitCode == 1) return true;
        result.EnsureSuccess();
        return false;
    }
}
