namespace FluentGit.Core;

public sealed record GitComparison(string LeftHash, string RightHash, IReadOnlyList<CommitFile> Files);

public sealed partial class GitRepository
{
    public async Task<IReadOnlyList<string>> ComparisonRefsAsync(CancellationToken cancellationToken = default)
        => Lines(await ReadAsync(["for-each-ref", "--sort=refname", "--format=%(refname:short)",
            "refs/heads", "refs/remotes", "refs/tags"], cancellationToken).ConfigureAwait(false));

    public async Task<GitComparison> CompareAsync(string left, string right, CancellationToken cancellationToken = default)
    {
        // Pin both revisions so an external fetch or checkout cannot change a comparison mid-inspection.
        Task<string> Resolve(string rev) => ReadAsync(["rev-parse", "--verify", RefArgument(rev) + "^{commit}"], cancellationToken);
        var revisions = await Task.WhenAll(Resolve(left), Resolve(right)).ConfigureAwait(false);
        var leftHash = revisions[0].Trim();
        var rightHash = revisions[1].Trim();
        var output = await ReadAsync(["diff", "--no-ext-diff", "--name-status", "--find-renames", "-z", leftHash, rightHash, "--"],
            cancellationToken).ConfigureAwait(false);
        return new(leftHash, rightHash, ParseNameStatus(output));
    }

    public Task<string> ComparisonDiffAsync(GitComparison comparison, CommitFile file, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "diff", "--no-ext-diff", "--no-color", "--find-renames",
            RefArgument(comparison.LeftHash), RefArgument(comparison.RightHash), "--" };
        if (file.OriginalPath != null) args.Add(file.OriginalPath);
        args.Add(file.Path);
        return ReadPreviewAsync(args, cancellationToken);
    }

    private static IReadOnlyList<CommitFile> ParseNameStatus(string output)
    {
        var fields = Fields(output);
        var files = new List<CommitFile>();
        for (var i = 0; i < fields.Length;)
        {
            var status = fields[i++];
            string? oldPath = status[0] is 'C' or 'R' ? fields[i++] : null;
            files.Add(new(fields[i++], status, oldPath));
        }
        return files;
    }
}
