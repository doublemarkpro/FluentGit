using System.Diagnostics;
using FluentGit.Core;

internal static class DevelopmentActivityAcceptance
{
    internal static async Task RunAsync(string scratch)
    {
        var a = (await GitRepository.InitAsync(Path.Combine(scratch, "A", "同名"))).Root;
        var b = (await GitRepository.InitAsync(Path.Combine(scratch, "B", "同名"))).Root;
        var empty = (await GitRepository.InitAsync(Path.Combine(scratch, "empty-repository"))).Root;
        var missing = Path.Combine(scratch, "missing");
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var day = new DateOnly(2026, 12, 8);
        await Commit(a, "2026-12-07T15:59:59Z", "outside start");
        await Commit(a, "2026-12-07T16:00:00Z", "start boundary");
        await Git(a, null, "checkout", "-b", "topic");
        await Commit(a, "2026-12-08T03:00:00Z", "仅在分支上的更改");
        await Git(a, null, "tag", "also-reachable");
        await Git(a, null, "checkout", "main");
        await Commit(a, "2026-12-08T16:00:00Z", "outside end");
        await File.WriteAllTextAsync(Path.Combine(a, "unsaved"), "working copy");
        await Git(a, "2026-12-08T13:00:00Z", "stash", "push", "-u");
        await Commit(b, "2026-12-08T15:59:59Z", "end boundary");

        var result = await DevelopmentActivity.ReadAsync([a, b, a, empty, missing], day, day, zone: zone);
        if (!result.Commits.Select(c => c.Subject).SequenceEqual(new[] { "end boundary", "仅在分支上的更改", "start boundary" }) ||
            result.Commits[0].Root != b || result.Commits[1].Root != a || result.Errors.Keys.Single() != missing ||
            result.Commits.Any(c => c.Day != day || c.Hash.Length != 40 || c.Author != "FluentGit Smoke"))
            throw new Exception("Incorrect cross-repository day, ordering, root identity, refs or partial failure handling");
        var only = await DevelopmentActivity.ReadAsync([a], day, day.AddDays(1), zone: zone);
        if (only.Commits.Count != 3 || only.Commits[0].Subject != "outside end" || only.Commits[0].Day != day.AddDays(1))
            throw new Exception("Repository/date filter or stash exclusion failed");
        var none = await DevelopmentActivity.ReadAsync([empty], day, day, zone: zone);
        if (none.Commits.Count != 0 || none.Errors.Count != 0) throw new Exception("Empty repository treated as a failure");
        try { await DevelopmentActivity.ReadAsync([a], day, day, new CancellationToken(true)); throw new Exception("Activity read ignored cancellation"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS cross-repository timeline and calendar source, inclusive local days, aliases with identical folder names, branches, deduplication, stash exclusion, selection, missing/empty repositories and cancellation");
    }

    private static Task Commit(string repo, string time, string subject) => Git(repo, time, "commit", "--allow-empty", "-m", subject);
    private static async Task Git(string repo, string? time, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = repo, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        if (time != null) info.Environment["GIT_AUTHOR_DATE"] = info.Environment["GIT_COMMITTER_DATE"] = time;
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(process.WaitForExitAsync(), output, error);
        if (process.ExitCode != 0) throw new Exception(error.Result);
    }
}
