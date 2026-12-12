namespace FluentGit.Core;

public sealed record ActivityTotals(int Commits, int Projects, long Added, long Deleted);
public sealed record ActivityInsights(ActivityTotals Today, ActivityTotals Week, ActivityTotals Month,
    IReadOnlyList<(DateOnly Day, int Count)> Trend)
{
    public static ActivityInsights Summarize(IReadOnlyList<ActivityCommit> commits, DateOnly today, string author)
    {
        var query = author.Trim();
        var filtered = commits.Where(c => c.Day <= today && (query.Length == 0 ||
            AuthorLabel(c).Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        ActivityTotals Count(DateOnly start)
        {
            var period = filtered.Where(c => c.Day >= start).ToArray();
            return new(period.Length, period.Select(c => c.Root).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                period.Sum(c => c.AddedLines), period.Sum(c => c.DeletedLines));
        }
        var counts = filtered.CountBy(c => c.Day).ToDictionary();
        var trend = Enumerable.Range(-13, 14).Select(today.AddDays).Select(d => (d, counts.GetValueOrDefault(d))).ToArray();
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return new(Count(today), Count(monday), Count(new(today.Year, today.Month, 1)), trend);
    }

    public static string AuthorLabel(ActivityCommit commit) =>
        string.IsNullOrWhiteSpace(commit.AuthorEmail) ? commit.Author : $"{commit.Author} <{commit.AuthorEmail}>";
}
