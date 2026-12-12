using System.Globalization;
using System.Text;

namespace FluentGit.Core;

public enum ActivityPeriod { Week, Month }
public sealed record ActivityAuthor(string Name, string Email)
{
    public override string ToString() => $"{Name} <{Email}>";
}
public sealed record ActivityBucket(DateOnly Start, DateOnly End, IReadOnlyDictionary<ActivityAuthor, int> ByAuthor)
{
    public int Count(ActivityAuthor? author = null) => author is null ? ByAuthor.Values.Sum() : ByAuthor.GetValueOrDefault(author);
}
public sealed record RepositoryActivity(IReadOnlyList<ActivityBucket> Buckets, IReadOnlyList<ActivityAuthor> Authors);

public sealed partial class GitRepository
{
    public async Task<RepositoryActivity> ActivityAsync(ActivityPeriod period, string? revision = null,
        DateOnly? asOf = null, TimeZoneInfo? zone = null, CancellationToken cancellationToken = default)
    {
        zone ??= TimeZoneInfo.Local;
        var today = asOf ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var endBucket = period switch
        {
            ActivityPeriod.Week => today.AddDays(-(((int)today.DayOfWeek + 6) % 7)),
            ActivityPeriod.Month => new DateOnly(today.Year, today.Month, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };
        DateOnly Shift(DateOnly date, int count) => period == ActivityPeriod.Week ? date.AddDays(7 * count) : date.AddMonths(count);
        var first = Shift(endBucket, -11);
        var counts = Enumerable.Range(0, 12).Select(_ => new Dictionary<ActivityAuthor, int>()).ToArray();
        var fields = await ActivityFieldsAsync("%ct%x00%aN%x00%aE", first, today, revision, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < fields.Length; i += 3)
        {
            var instant = DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[i], CultureInfo.InvariantCulture));
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
            if (date < first || date > today) continue;
            var index = period == ActivityPeriod.Week ? (date.DayNumber - first.DayNumber) / 7 : (date.Year - first.Year) * 12 + date.Month - first.Month;
            var author = new ActivityAuthor(fields[i + 1], fields[i + 2]);
            counts[index][author] = counts[index].GetValueOrDefault(author) + 1;
        }
        var buckets = counts.Select((items, i) => new ActivityBucket(Shift(first, i), i == 11 ? today : Shift(first, i + 1).AddDays(-1), items)).ToArray();
        var authors = counts.SelectMany(b => b.Keys).Distinct().OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(buckets, authors);
    }

    internal async Task<List<ActivityCommit>> ActivityCommitsAsync(DateOnly start, DateOnly end, TimeZoneInfo zone, CancellationToken token)
    {
        var fields = await ActivityFieldsAsync("%ct%x00%H%x00%aN%x00%aE%x00%s", start, end, null, token).ConfigureAwait(false);
        var results = new List<ActivityCommit>();
        for (int i = 0; i < fields.Length; i += 5)
        {
            token.ThrowIfCancellationRequested();
            var timestamp = DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[i], CultureInfo.InvariantCulture));
            var local = TimeZoneInfo.ConvertTime(timestamp, zone);
            var day = DateOnly.FromDateTime(local.DateTime);
            if (day >= start && day <= end)
                results.Add(new(Root, fields[i + 1], fields[i + 2], fields[i + 4], local) { AuthorEmail = fields[i + 3] });
        }
        return results;
    }

    internal async Task ReadActivityLineCountsAsync(List<ActivityCommit> commits, CancellationToken token)
    {
        // Work on the same snapshot of hashes as the timeline. Skip merge diffs so merged work is counted once.
        var args = new[] { "diff-tree", "--stdin", "--root", "-r", "--diff-merges=off", "--find-renames",
            "--no-ext-diff", "--no-textconv", "--format=%H", "--numstat" };
        var prefix = HasReplacementRefs ? null : HistoryContext() + '\0';
        var pending = new List<int>();
        for (int i = 0; i < commits.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (prefix != null && LineCounts.TryGet(prefix + commits[i].Hash, out var counts))
                commits[i] = commits[i] with { AddedLines = counts.Added, DeletedLines = counts.Deleted };
            else pending.Add(i);
        }
        for (int first = 0; first < pending.Count; first += 256)
        {
            var batch = pending.GetRange(first, Math.Min(256, pending.Count - first));
            var indices = batch.ToDictionary(i => commits[i].Hash);
            var output = await ReadAsync(args, token, string.Join('\n', indices.Keys) + "\n").ConfigureAwait(false);
            using var lines = new StringReader(output);
            int index = -1;
            long added = 0, deleted = 0;
            void Save()
            {
                if (index >= 0) commits[index] = commits[index] with { AddedLines = added, DeletedLines = deleted };
            }
            while (lines.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (indices.TryGetValue(line, out int next))
                {
                    Save(); index = next; added = deleted = 0;
                    continue;
                }
                // Without -z Git quotes embedded tabs and newlines in names. Binary files have "-" for both counts.
                var fields = line.Split('\t', 3);
                if (fields.Length == 3 && long.TryParse(fields[0], out long a) && long.TryParse(fields[1], out long d))
                {
                    added += a; deleted += d;
                }
            }
            Save();
            if (prefix != null)
                foreach (var i in batch)
                    LineCounts.Store(prefix + commits[i].Hash, (commits[i].AddedLines, commits[i].DeletedLines), 16);
        }
    }

    private async Task<string[]> ActivityFieldsAsync(string format, DateOnly start, DateOnly end, string? revision, CancellationToken token)
    {
        // Use a wide UTC envelope. Only the caller's local calendar dates determine inclusion.
        static long Epoch(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        var args = new List<string> { "log", "-z", "--format=" + format,
            $"--since-as-filter=@{Epoch(start) - 172800}", $"--until=@{Epoch(end) + 172800}" };
        if (revision == null) args.AddRange(["--exclude=refs/stash", "--all"]);
        else args.Add(RefArgument(revision));
        args.Add("--");
        string? key = null;
        if (revision == null && await GraphSnapshotAsync(token).ConfigureAwait(false) is { } snapshot)
        {
            key = snapshot + '\0' + File.GetLastWriteTimeUtc(Path.Combine(Root, ".mailmap")).Ticks + '\0' + string.Join('\0', args);
            if (ActivitySnapshots.TryGet(key, out var hit)) return Fields(Encoding.UTF8.GetString(hit));
        }
        var data = await ReadAsync(args, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (key != null && data.Length <= 12 * 1024 * 1024)
        {
            // Keep one compact payload, not hundreds of thousands of strings or
            // mutable lists with per-query time zone and line count projections.
            var bytes = Encoding.UTF8.GetBytes(data);
            ActivitySnapshots.Store(key, bytes, bytes.Length);
        }
        return Fields(data);
    }
}
