using System.Diagnostics;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task PerformanceAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "cache"));
        await CommitFileAsync(repo, "test.txt", "first");
        var first = await repo.FileTimelineAsync("HEAD", "test.txt");
        Check(first.Count == 1 && ReferenceEquals(first, await repo.FileTimelineAsync("HEAD", "test.txt")), "file history hit");
        var page = await repo.HistoryAsync(cachePage: true);
        Check(ReferenceEquals(page, await repo.HistoryAsync(cachePage: true)), "repeat graph page reuses object");
        await CliAsync(repo.Root, "tag", "updated");
        Check((await repo.HistoryAsync(cachePage: true))[0].Refs.Contains("updated"), "invalidate decorations on tag creation");
        Check(ReferenceEquals(first, await repo.FileTimelineAsync("HEAD", "test.txt")), "unrelated tags preserve file history");
        Task<DevelopmentActivity> Stats() => DevelopmentActivity.ReadAsync([repo.Root], new(2000, 1, 1), new(2099, 1, 1), includeLineCounts: true);
        Check((await Stats()).Commits.Single().AddedLines == 1, "initial statistics");
        await CommitFileAsync(repo, "test.txt", "second");
        Check((await repo.FileTimelineAsync("HEAD", "test.txt")).Count == 2, "new file revision invalidates history");
        Check((await repo.HistoryAsync(cachePage: true)).Count == 2, "new revision invalidates graph");
        var report = await Stats();
        Check(report.Commits.Sum(c => c.AddedLines) == 2 && report.Commits.Sum(c => c.DeletedLines) == 1, "incremental statistics");
        await ExpectAsync<OperationCanceledException>(() => repo.FileTimelineAsync("HEAD", "test.txt", new(true)));
        await ExpectAsync<OperationCanceledException>(() => repo.HistoryAsync(cachePage: true, cancellationToken: new(true)));
        var patch = "diff --git a/src b/src\r\n@@ -3,2 +3,3 @@\r\n-old\r\n+new\r\n+more\r\n same\r\n@@ -15 +16 @@\n-old2\n+new2";
        var index = new PatchIndex(patch, false, true);
        Check(index.Count == 9 && index.Hunks.SequenceEqual([1, 6]) && index.Read(0).Left == "a/src b/src" &&
            index.Read(2) == ('-', 3, 3, "old", "new") && index.Read(5) == (' ', 4, 5, " same", ""), "CRLF, hunks and pairs");
        var split = new PatchIndex(patch, true);
        Check(split.Count == 6 && split.Read(2) == ('|', 0, 4, "", "more") && split.Read(5) == ('|', 15, 16, "old2", "new2"), "side-by-side pairs");
        var generated = "@@ -0,0 +1,100000 @@\n" + string.Concat(Enumerable.Repeat("+code\n", 100000));
        var large = new PatchIndex(generated, false);
        Check(large.Count == 100001 && large.Read(100000).New == 100000 && large.Read(PatchIndex.PageSize).Right == "code", "100,000 line diff random access");
        Check(large.HunkRange(0) == (0, 0, 1, 100000) && index.HunkRange(0) == (3, 4, 3, 5), "cross-page hunks retain full line range");
        await ExpectAsync<OperationCanceledException>(() => Task.FromResult(new PatchIndex(generated, false, token: new(true))));
    }

    private static async Task BenchmarkAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "history"));
        var start = new ProcessStartInfo("git", "fast-import --quiet") { WorkingDirectory = repo.Root,
            RedirectStandardInput = true, UseShellExecute = false, StandardInputEncoding = new System.Text.UTF8Encoding(false) };
        using var process = Process.Start(start)!;
        var data = process.StandardInput;
        data.AutoFlush = false;
        for (int i = 0; i < 100_000; i++)
        {
            var message = $"Revision {i}";
            data.Write($"commit refs/heads/main\ncommitter Test <example@example.invalid> {1700000000 + i} +0000\ndata {message.Length}\n{message}\n");
            if (i % 1000 == 0) data.Write($"M 100644 inline test.txt\ndata {i.ToString().Length}\n{i}\n");
            data.Write('\n');
        }
        data.Close();
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, "100,000 commit repository");
        var clock = Stopwatch.StartNew();
        async Task Measure(string name, Func<Task<bool>> read)
        {
            clock.Restart();
            var ok = await read();
            clock.Stop();
            Check(ok, $"{name} {clock.ElapsedMilliseconds} ms (managed memory {GC.GetTotalMemory(false) / 1048576} MiB)");
        }
        foreach (int skip in new[] { 0, 150, 99_850, 99_850 })
            await Measure($"150 commits at offset {skip}", async () =>
            {
                var page = await repo.HistoryAsync(skip: skip, take: 150, cachePage: true);
                return page.Count == 150 && page[0].Subject == $"Revision {99_999 - skip}";
            });
        for (int i = 0; i < 2; i++)
            await Measure("file timeline", async () => (await repo.FileTimelineAsync("HEAD", "test.txt")).Count == 100);
        var paths = new List<string> { repo.Root };
        for (int i = 1; i < 20; i++)
        {
            var other = await GitRepository.InitAsync(Path.Combine(scratch, $"project-{i}"));
            await CommitFileAsync(other, "test.txt", $"Project {i}");
            paths.Add(other.Root);
        }
        for (int i = 0; i < 2; i++)
            await Measure("20 repositories", async () =>
            {
                var result = await DevelopmentActivity.ReadAsync(paths, new(2023, 1, 1), new(2099, 1, 1));
                return result.Commits.Count == 100_019 && result.Errors.Count == 0;
            });
    }
}
