using System.ComponentModel;

namespace FluentGit.Core;

public sealed record ActivityCommit(string Root, string Hash, string Author, string Subject, DateTimeOffset Time)
{
    public string AuthorEmail { get; init; } = "";
    public DateOnly Day => DateOnly.FromDateTime(Time.DateTime);
    public long AddedLines { get; init; }
    public long DeletedLines { get; init; }
}

public sealed record DevelopmentActivity(IReadOnlyList<ActivityCommit> Commits, IReadOnlyDictionary<string, string> Errors)
{
    // Keep the complete result for switching filters without another git log.
    // The first selected project in display order owns each shared commit.
    public IReadOnlyList<ActivityCommit> Filter(IEnumerable<string> projectOrder, bool deduplicate,
        IReadOnlySet<string>? authorEmails, out int duplicates)
    {
        duplicates = 0;
        var rows = authorEmails is not { Count: > 0 } ? Commits : Commits.Where(c => authorEmails.Contains(c.AuthorEmail)).ToArray();
        if (!deduplicate || rows.Count == 0) return rows;
        var ranks = projectOrder.Distinct(StringComparer.OrdinalIgnoreCase).Index()
            .ToDictionary(p => p.Item, p => p.Index, StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, ActivityCommit>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!owners.TryGetValue(row.Hash, out var previous) ||
                ranks.GetValueOrDefault(row.Root, int.MaxValue) < ranks.GetValueOrDefault(previous.Root, int.MaxValue))
                owners[row.Hash] = row;
        }
        duplicates = rows.Count - owners.Count;
        return duplicates == 0 ? rows : rows.Where(c => ReferenceEquals(owners[c.Hash], c)).ToArray();
    }

    public static async Task<DevelopmentActivity> ReadAsync(IEnumerable<string> paths, DateOnly start, DateOnly end,
        CancellationToken cancellationToken = default, TimeZoneInfo? zone = null, bool includeLineCounts = false)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        var roots = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        using var slots = new SemaphoreSlim(4);
        async Task<(List<ActivityCommit> Commits, string? Error)> Read(string path)
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var repo = await GitRepository.OpenAsync(path, cancellationToken).ConfigureAwait(false);
                var commits = await repo.ActivityCommitsAsync(start, end, zone ?? TimeZoneInfo.Local, cancellationToken).ConfigureAwait(false);
                if (includeLineCounts) await repo.ReadActivityLineCountsAsync(commits, cancellationToken).ConfigureAwait(false);
                return (commits, null);
            }
            catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException or Win32Exception)
            {
                return ([], ex.Message);
            }
            finally { slots.Release(); }
        }
        var reads = await Task.WhenAll(roots.Select(Read)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var commits = reads.SelectMany(r => r.Commits).OrderByDescending(c => c.Time)
            .ThenBy(c => c.Root, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Hash, StringComparer.Ordinal).ToArray();
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < roots.Length; i++)
            if (reads[i].Error is { } error) errors.Add(roots[i], error);
        return new(commits, errors);
    }
}
