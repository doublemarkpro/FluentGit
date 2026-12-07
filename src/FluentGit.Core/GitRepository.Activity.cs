using System.Globalization;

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
        // A broad UTC envelope avoids ambiguous/skipped local midnights. The local calendar date below
        // is authoritative. --since-as-filter also visits ancestors with non-monotonic commit times.
        static long MidnightEpoch(DateOnly date) => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        var args = new List<string> { "log", "-z", "--format=%ct%x00%aN%x00%aE",
            $"--since-as-filter=@{MidnightEpoch(first.AddDays(-2))}", $"--until=@{MidnightEpoch(today.AddDays(2))}" };
        if (revision is null) args.AddRange(["--exclude=refs/stash", "--all"]);
        else args.Add(RefArgument(revision));
        args.Add("--");
        var fields = Fields(await ReadAsync(args, cancellationToken).ConfigureAwait(false));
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
}
