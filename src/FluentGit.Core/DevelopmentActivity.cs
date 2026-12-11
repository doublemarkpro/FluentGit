using System.ComponentModel;

namespace FluentGit.Core;

public sealed record ActivityCommit(string Root, string Hash, string Author, string Subject, DateTimeOffset Time)
{
    public DateOnly Day => DateOnly.FromDateTime(Time.DateTime);
    public long AddedLines { get; init; }
    public long DeletedLines { get; init; }
}

public sealed record DevelopmentActivity(IReadOnlyList<ActivityCommit> Commits, IReadOnlyDictionary<string, string> Errors)
{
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
