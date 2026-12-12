namespace FluentGit.Core;

public enum SyncAdvice { NoVersions, Current, ReviewLocal, Receive, Upload, Integrate }

public sealed record SimpleSyncPlan(SimpleSyncReview Review, SyncAdvice Advice, IReadOnlyList<CommitFile> ToReceive,
    IReadOnlyList<CommitFile> ToSend, IReadOnlyList<string> Unsaved, IReadOnlyList<string> Overlap, bool Unrelated);

public sealed partial class GitRepository
{
    // Compare each reviewed tip against the common version. A direct tip-to-tip
    // diff mislabels files added on the other side as local deletions.
    public async Task<SimpleSyncPlan> PlanSyncAsync(RepositorySnapshot state, string remote, CancellationToken token = default)
    {
        var review = await CheckSyncAsync(state, remote, token).ConfigureAwait(false);
        string? basis = review.Incoming.Count == 0 ? review.Tip : review.Local;
        if (review.Diverged)
        {
            var result = await GitProcess.RunAsync(Root, ["merge-base", review.Local!, review.Tip!], token).ConfigureAwait(false);
            basis = result.ExitCode == 1 ? null : result.EnsureSuccess().Trim();
        }

        async Task<IReadOnlyList<CommitFile>> Changes(string? tip)
        {
            if (tip == null || tip == basis) return [];
            if (basis == null)
                return (await FilesAtAsync(tip, token).ConfigureAwait(false)).Select(path => new CommitFile(path, "A", null)).ToArray();
            return (await CompareAsync(basis, tip, token).ConfigureAwait(false)).Files;
        }

        var incoming = await Changes(review.Tip).ConfigureAwait(false);
        var outgoing = await Changes(review.Local).ConfigureAwait(false);
        var unsaved = review.State.Changes;
        static IEnumerable<string> Paths(IEnumerable<CommitFile> files) =>
            files.SelectMany(f => f.OriginalPath is string old ? new[] { old, f.Path } : [f.Path]);
        var local = Paths(outgoing).Concat(unsaved.SelectMany(f =>
            f.OriginalPath is string old ? new[] { old, f.Path } : [f.Path]));
        var overlap = Paths(incoming).Intersect(local, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        var advice = review switch
        {
            { Diverged: true } => SyncAdvice.Integrate,
            { CanReceive: true } => SyncAdvice.Receive,
            { Upload: not null } => SyncAdvice.Upload,
            { Dirty: true } => SyncAdvice.ReviewLocal,
            { Local: null } => SyncAdvice.NoVersions,
            _ => SyncAdvice.Current
        };
        return new(review, advice, incoming, outgoing, unsaved.Select(f => f.Path).ToArray(), overlap, review.Diverged && basis == null);
    }
}
