using FluentGit.Core;

internal static partial class Program
{
    private static async Task EasyAsync(string scratch)
    {
        // Monday falls in February but Sunday is in March.
        var today = new DateOnly(2026, 3, 1);
        ActivityCommit Insight(int days, string root, string author) =>
            new(root, days.ToString(), author, "", new DateTimeOffset(today.AddDays(days).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero))
            { AddedLines = 5, DeletedLines = 2, AuthorEmail = author + "@example.invalid" };
        ActivityCommit[] rows = [Insight(0, "one", "anna"), Insight(-6, "two", "anna"),
            Insight(-13, "three", "anna"), Insight(0, "four", "alex"), Insight(1, "future", "anna")];
        var insights = ActivityInsights.Summarize(rows, today, "ANNA@");
        Check(insights.Today == new ActivityTotals(1, 1, 5, 2) && insights.Month == insights.Today &&
            insights.Week == new ActivityTotals(2, 2, 10, 4) && insights.Trend.Count == 14 &&
            insights.Trend[0].Count == 1 && insights.Trend.Sum(e => e.Count) == 3,
            "insight cards and two weeks of local day counts filter author across month boundaries");
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "easy-acceptance"));
        string At(string path) => Path.Combine(repo.Root, path);
        await CommitFileAsync(repo, "main.c", "original");
        string before = await repo.ResolveCommitAsync("HEAD");
        Check(!(await repo.CaptureLocalSnapshotAsync()).Created, "no snapshots without edits");
        byte[] gbk = [0xD6, 0xD0, 0xCE, 0xC4, 10];
        await File.WriteAllBytesAsync(At("main.c"), gbk);
        await File.WriteAllTextAsync(At("test.obj"), "object");
        await File.WriteAllTextAsync(At(".env"), "private");
        await File.WriteAllTextAsync(At("config.txt"), "password=demo-placeholder");
        await File.WriteAllTextAsync(At("new.txt"), "new");
        using (var large = File.Create(At("large.dat"))) large.SetLength(11 * 1024 * 1024);
        var check = await repo.InspectProjectAsync();
        Check(check.Warnings.Any(w => w.EndsWith("main.c")) && check.Warnings.Any(w => w.EndsWith("large.dat")) &&
            check.Warnings.Any(w => w.EndsWith(".env")) && check.CheckedEncoding > 0,
            "project health flags non-UTF8 source, large files and private names");
        Check(check.SuggestedIgnores.SequenceEqual(["test.obj"]) && repo.LocalIgnoreRules().Count == 0, "ignore review is read-only");
        await repo.IgnoreLocalAsync(check.SuggestedIgnores, false);
        Check((await repo.InspectProjectAsync()).SuggestedIgnores.Count == 0, "local ignore suggestion can be applied");
        await repo.RestoreLocalRuleAsync(repo.LocalIgnoreRules().Single());
        Check(File.Exists(At("test.obj")) && (await repo.InspectProjectAsync()).SuggestedIgnores.Count == 1, "undo local ignore");
        var captured = await repo.CaptureLocalSnapshotAsync();
        var saved = (await repo.LocalSnapshotsAsync()).Single();
        Check(captured is { Created: true, Files: 2, Skipped: 4 } && saved.Paths.SequenceEqual(["main.c", "new.txt"]),
            "snapshot only copies eligible files");
        Check(!(await repo.CaptureLocalSnapshotAsync()).Created && (await repo.LocalSnapshotsAsync()).Count == 1,
            "identical snapshots deduplicate");
        await File.WriteAllTextAsync(At("main.c"), "staged\n");
        await repo.StageAsync(["main.c"]);
        var review = await repo.ReviewSnapshotFileAsync(saved, "main.c");
        await File.WriteAllTextAsync(At("main.c"), "changed\n");
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(review));
        Check(await File.ReadAllTextAsync(At("main.c")) == "changed\n", "snapshot restore rejects stale preview");
        review = await repo.ReviewSnapshotFileAsync(saved, "main.c");
        await repo.RestoreDiscardAsync(review);
        Check((await File.ReadAllBytesAsync(At("main.c"))).SequenceEqual(gbk) &&
            (await repo.DiscardHistoryAsync()).Single().Path == "main.c", "restore GBK bytes with backup");
        review = await repo.ReviewVersionFileAsync(before, "main.c");
        Check(review.Saved.Text == "original\n" && !review.Identical, "historical file preview");
        await repo.RestoreDiscardAsync(review);
        Check(await File.ReadAllTextAsync(At("main.c")) == "original\n" &&
            await File.ReadAllTextAsync(At("new.txt")) == "new" && (await repo.DiscardHistoryAsync()).Count == 2 &&
            (await repo.SnapshotAsync()).Changes.Single(f => f.Path == "main.c").Staged &&
            await repo.ResolveCommitAsync("HEAD") == before, "single file recovery preserves staged work, unrelated files and HEAD");
        await ExpectAsync<ArgumentException>(() => repo.ReviewVersionFileAsync("HEAD", "main.c"));
        await ExpectAsync<InvalidOperationException>(() => repo.ReviewVersionFileAsync(before, "new.txt"));
        var other = await GitRepository.InitAsync(Path.Combine(scratch, "easy-second"));
        await ExpectAsync<InvalidOperationException>(() => other.ReviewSnapshotFileAsync(saved, "new.txt"));
        await CommitFileAsync(other, ".gitattributes", "*.c text eol=lf working-tree-encoding=GB2312");
        const string source = "中文 文件.c";
        var file = Path.Combine(other.Root, source);
        await File.WriteAllBytesAsync(file, gbk);
        await other.StageAsync([source]);
        await other.CommitAsync("encoded file");
        var health = await other.InspectProjectAsync();
        Check(!health.Warnings.Any(w => w.EndsWith(source)), "health accepts declared GB2312 source");
        File.Delete(file);
        var encoded = await other.ReviewVersionFileAsync(await other.ResolveCommitAsync("HEAD"), source);
        await other.RestoreDiscardAsync(encoded);
        Check((await File.ReadAllBytesAsync(file)).SequenceEqual(gbk) && (await other.SnapshotAsync()).Changes.Count == 0,
            "one-file recovery applies checkout encoding and restores missing source");
        var prior = Environment.GetEnvironmentVariable("FLUENTGIT_PROFILE");
        try
        {
            Environment.SetEnvironmentVariable("FLUENTGIT_PROFILE", Path.Combine(scratch, "easy-profile"));
            var settings = new FluentGit.ClientSettings();
            var seen = DateTimeOffset.UtcNow.AddDays(-8);
            var dirty = new DashboardStatus(repo.Root) { Changes = 1 };
            settings.ObserveDirty(dirty, seen);
            settings.ObserveDirty(dirty, seen.AddDays(1));
            settings.ObserveDirty(new(repo.Root) { Error = "offline" }, seen.AddDays(2));
            Check(FluentGit.ClientSettings.Load().DirtySince[repo.Root] == seen, "first dirty observation persists across failed reads");
            settings.ObserveDirty(new(repo.Root), DateTimeOffset.UtcNow);
            Check(!FluentGit.ClientSettings.Load().DirtySince.ContainsKey(repo.Root), "clean workspace resets pending age");
            var local = FluentGit.EasyLocalData.For(repo);
            Check(local.SnapshotMinutes == 0 && local.Drafts.Count == 0 && local.Marks.Count == 0, "automatic snapshots default to off");
            local.SnapshotMinutes = 15;
            local.Drafts["main"] = "draft";
            local.Marks[before] = new("本机备注", true, 2);
            Check(local.Save(), "save local version markers and branch draft");
            var reopened = FluentGit.EasyLocalData.For(await GitRepository.OpenAsync(repo.Root));
            Check(reopened.SnapshotMinutes == 15 && reopened.Marks[before] == local.Marks[before] &&
                reopened.Drafts["main"] == "draft" && FluentGit.EasyLocalData.For(other).Drafts.Count == 0,
                "local notes, colors, stars, draft and interval survive restart per workspace");
            var exported = Path.Combine(scratch, "easy-user-settings.json");
            await settings.ExportProfileAsync(exported);
            string data = await File.ReadAllTextAsync(exported);
            Check(!data.Contains("draft") && !data.Contains(before) && !data.Contains("DirtySince"),
                "private notes, draft and worktree observations stay out of settings export");
        }
        finally { Environment.SetEnvironmentVariable("FLUENTGIT_PROFILE", prior); }
        File.Delete(At("large.dat"));
        for (int i = 0; i < 21; ++i)
        {
            await File.WriteAllTextAsync(At("new.txt"), i.ToString());
            await repo.CaptureLocalSnapshotAsync();
        }
        var retained = await repo.LocalSnapshotsAsync();
        Check(retained.Count == 20 && (await repo.ReviewSnapshotFileAsync(retained[0], "new.txt")).Saved.Text == "20",
            "retain latest 20 snapshots");
        var newest = Directory.EnumerateFiles(At(".git/fluentgit-snapshots"), "*.zip").OrderDescending().First();
        await File.AppendAllTextAsync(newest, "tamper");
        await ExpectAsync<InvalidDataException>(() => repo.ReviewSnapshotFileAsync(retained[0], "new.txt"));
        Check(await File.ReadAllTextAsync(At("new.txt")) == "20", "snapshot integrity verified before restore");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await ExpectAsync<OperationCanceledException>(() => repo.CaptureLocalSnapshotAsync(cancel.Token));
    }
}
