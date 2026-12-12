namespace FluentGit.Core;

// NextOffset addresses the unfiltered history of Head, even if the branch moves between requests.
public sealed record SimpleVersionPage(string Head, IReadOnlyList<GitCommit> Versions, int? NextOffset);

public sealed partial class GitRepository
{
    public async Task<SimpleVersionPage> SearchVersionsAsync(string revision, string query,
        int skip = 0, int take = 60, IProgress<int>? progress = null, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, 1000);
        token.ThrowIfCancellationRequested();
        string head = revision.Length is 40 or 64 && revision.All(Uri.IsHexDigit)
            ? revision : await ResolveCommitAsync(revision, token).ConfigureAwait(false);
        var term = query.Trim();
        bool Contains(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
        bool InMessage(GitCommit c) => Contains(c.Subject) || Contains(c.Author) || Contains(c.Email) ||
            Contains(c.Hash) || Contains(c.Body);

        var results = new List<GitCommit>(take);
        while (true)
        {
            // Batch path lookups instead of spawning a Git process for each commit.
            var batch = term.Length == 0 ? take + 1 : Math.Clamp(take * 4, 128, 512);
            var page = await HistoryAsync(head, skip, batch, cancellationToken: token).ConfigureAwait(false);
            var byPath = term.Length == 0 ? null :
                await FindPathMatchesAsync(page.Where(c => !InMessage(c)), term, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            foreach (var commit in page)
            {
                if (byPath == null || byPath.Contains(commit.Hash) || InMessage(commit))
                {
                    // Stop just before the next match so a final full page has no empty "Load more".
                    if (results.Count == take) return new(head, results, skip);
                    results.Add(commit);
                }
                skip++;
            }
            if (page.Count < batch) return new(head, results, null);
            progress?.Report(skip);
        }
    }
}
