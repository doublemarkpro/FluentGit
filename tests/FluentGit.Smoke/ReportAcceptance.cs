using FluentGit.Core;

internal static partial class Program
{
    private static async Task ReportsAsync(string scratch)
    {
        var periods = ReportPeriod.Presets(new(2024, 3, 3));
        Check(periods[0].Start == new DateOnly(2024, 2, 26) && periods[0].End == new DateOnly(2024, 3, 3)
            && periods[1].Start == new DateOnly(2024, 2, 19) && periods[1].End == new DateOnly(2024, 2, 25)
            && periods[2].Start == new DateOnly(2024, 3, 1) && periods[3].End == new DateOnly(2024, 2, 29)
            && ReportPeriod.Presets(new(2025, 1, 1))[3].Start == new DateOnly(2024, 12, 1),
            "report periods use local Mondays, leap days and year boundaries");

        var folder = Directory.CreateDirectory(Path.Combine(scratch, "reports")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(folder, "first"));
        await CommitFileAsync(repo, "source.c", "=SUM(1,2) \"报告\" [link](url) <span>");
        var clone = await GitRepository.CloneAsync(repo.Root, Path.Combine(folder, "second"));
        await CliAsync(clone.Root, "config", "user.email", "bob@example.invalid");
        await CommitFileAsync(clone, "source.c", "更新数据");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var period = new ReportPeriod("Report", today.AddDays(-1), today);
        var activity = await DevelopmentActivity.ReadAsync([repo.Root, clone.Root], period.Start, period.End, includeLineCounts: true);
        var projects = new Dictionary<string, string> { [repo.Root] = "同名", [clone.Root] = "同名" };
        var rows = activity.Filter(projects.Keys, true, null, out int duplicates);
        var report = new ActivityReport(period, rows, projects, [], true, duplicates);
        var projectsSummary = report.Sections(false);
        Check(report.Total.Commits.Count == 2 && report.Total.Added == 2 && report.Total.Deleted == 1
            && duplicates == 1 && report.Sections(true).Count == 2 && projectsSummary.Count == 2
            && projectsSummary[0].Name != projectsSummary[1].Name && projectsSummary.All(s => s.Added == 1),
            "report preview matches deduplicated heatmap and distinguishes project aliases and author emails");
        var md = Path.Combine(folder, "工作报告.md");
        var csv = Path.Combine(folder, "commits.csv");
        await report.SaveAsync(md, false, false);
        await report.SaveAsync(csv, true, true);
        var markdown = File.ReadAllText(md);
        var table = File.ReadAllText(csv);
        Check(File.ReadAllLines(csv).Length == 3 && File.ReadAllBytes(csv).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble)
            && table.Contains("\"'=SUM(1,2) \"\"报告\"\"") && markdown.Contains("\\[link\\](url) \\<span\\>")
            && !table.Contains(folder) && !markdown.Contains(folder)
            && rows.All(c => table.Split(c.Hash).Length == 2 && markdown.Split(c.Hash).Length == 2),
            "report export preserves full hashes and Chinese text, suppresses paths and escapes formulas and markup");
        HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase) { "BOB@example.invalid" };
        var filtered = activity.Filter(projects.Keys, false, selected, out int skipped);
        var byBob = new ActivityReport(period, filtered, projects, selected, false, skipped);
        await byBob.SaveAsync(csv, false, true);
        Check(byBob.Total.Commits.Count == 1 && byBob.Sections(true).Count == 1 && File.ReadAllLines(csv).Length == 2
            && !File.ReadAllText(csv).Contains("SUM(") && File.ReadAllText(csv).Contains("更新数据"),
            "report export honors the current author's email selection");
        await ExpectAsync<OperationCanceledException>(() => report.SaveAsync(md, true, false, new CancellationToken(true)));
        await ExpectAsync<ArgumentException>(() => report.SaveAsync(md, false, true));
        Check(File.ReadAllText(md) == markdown && !Directory.EnumerateFiles(folder, "*.tmp").Any(),
            "cancellation and invalid extensions leave the previous report intact");
    }
}
