using System.Diagnostics;
using FluentGit.Core;
using FluentGit;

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
        await File.WriteAllTextAsync(Path.Combine(empty, "notes.txt"), "one\ntwo\n");
        await File.WriteAllBytesAsync(Path.Combine(empty, "binary.dat"), [0, 1, 0, 2]);
        await Git(empty, null, "add", ".");
        await Commit(empty, "2026-12-08T01:00:00Z", "add text and binary");
        await Git(empty, null, "checkout", "-b", "edits");
        await File.WriteAllTextAsync(Path.Combine(empty, "notes.txt"), "one\nthree\nfour\n");
        await Git(empty, null, "add", ".");
        await Commit(empty, "2026-12-08T02:00:00Z", "edit text");
        await Git(empty, null, "mv", "notes.txt", "notes renamed.txt");
        await Commit(empty, "2026-12-08T03:00:00Z", "rename text");
        await Git(empty, null, "checkout", "main");
        await Git(empty, "2026-12-08T04:00:00Z", "merge", "--no-ff", "edits", "-m", "merge edits");
        var replayRepo = await GitRepository.OpenAsync(empty);
        var history = await replayRepo.HistoryAsync(includeStashes: false);
        var replay = CommitReplayStep.FromHistory(history);
        var merge = replay.Last();
        if (merge.Commit.Subject != "merge edits" || merge.VisibleParents.Count != 2 ||
            !merge.VisibleParents.Select(p => replay[p].Commit.Hash).SequenceEqual(merge.Commit.Parents) ||
            replay[merge.VisibleParents[0]].Lane == replay[merge.VisibleParents[1]].Lane ||
            replay.Where((s, i) => s.VisibleParents.Any(p => p >= i)).Any() ||
            CommitReplayStep.FromHistory(history.Take(1).ToArray()).Single().VisibleParents.Count != 0)
            throw new Exception("Commit playback lost the topological order or connected the wrong parent");
        Console.WriteLine("PASS commit playback follows real merge parents and omits edges outside the displayed history");
        var heat = await DevelopmentActivity.ReadAsync([empty, b], day, day, zone: zone, includeLineCounts: true);
        var stats = heat.Commits.ToDictionary(c => c.Subject);
        if (stats.Count != 5 || stats["add text and binary"] is not { AddedLines: 2, DeletedLines: 0 } ||
            stats["edit text"] is not { AddedLines: 2, DeletedLines: 1 } ||
            heat.Commits.Sum(c => c.AddedLines + c.DeletedLines) != 5 || heat.Errors.Count != 0)
            throw new Exception("Heatmap line counts lost root edits or double-counted merges, renames or binary changes");
        Console.WriteLine("PASS heatmap commit and line totals across repositories, including root, merge, rename, binary and empty commits");
        var clone = Path.Combine(scratch, "activity copy");
        await GitRepository.CloneAsync(empty, clone);
        var doubled = await DevelopmentActivity.ReadAsync([empty, clone], day, day, zone: zone, includeLineCounts: true);
        var unique = doubled.Filter([clone, empty], true, null, out var duplicates);
        if (duplicates != 4 || unique.Count != 4 || unique.Any(c => c.Root != clone) || unique.Sum(c => c.AddedLines + c.DeletedLines) != 5 ||
            doubled.Filter([empty, clone], false, null, out _).Count != 8 || doubled.Filter([empty, clone], true, null, out _).Any(c => c.Root != empty))
            throw new Exception("Duplicate clones must preserve project priority and count lines once");
        Console.WriteLine("PASS clone deduplication, optional per-directory totals and drag ordering");
        var filter = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "nobody@example.invalid" };
        if (doubled.Filter([clone, empty], true, filter, out _).Count != 0) throw new Exception("Wrong email filter");
        filter.Add(unique[0].AuthorEmail.ToUpperInvariant());
        if (unique[0].AuthorEmail.Length == 0 || doubled.Filter([clone, empty], true, filter, out _).Count != 4)
            throw new Exception("Author filtering lost matches");
        Console.WriteLine("PASS author email filtering, multiple aliases and combined deduplication");
        CheckCatalog(scratch, a, b, clone);
        var scanRoot = Path.Combine(scratch, "scan");
        var parent = await GitRepository.InitAsync(scanRoot);
        var nested = await GitRepository.InitAsync(Path.Combine(scanRoot, "A", "同名"));
        var linked = Path.Combine(scanRoot, "B", "同名");
        Directory.CreateDirectory(Path.GetDirectoryName(linked)!);
        await Git(a, null, "worktree", "add", "--detach", linked, "HEAD");
        var bare = Path.Combine(scanRoot, ".hidden", "archive");
        await Git(parent.Root, null, "init", "--bare", bare);
        var invalid = Directory.CreateDirectory(Path.Combine(scanRoot, "broken")).FullName;
        await File.WriteAllTextAsync(Path.Combine(invalid, ".git"), "gitdir: missing");
        var reports = new List<RepositoryScanProgress>();
        var scan = await RepositoryDiscovery.ScanAsync(scanRoot, progress: new ScanObserver(reports.Add));
        if (!scan.Roots.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals([parent.Root, nested.Root, linked, bare]) ||
            scan.Roots.Count != 4 || scan.Skipped != 1)
            throw new Exception("Folder scan lost a root, nested worktree or bare repository, or included Git internals");
        if (reports[0].Directory != scanRoot || reports[0].EstimatedPercent != 0 ||
            reports[^1] is not { Scanned: 8, Remaining: 0, Repositories: 4, EstimatedPercent: 100 } ||
            reports.SkipLast(1).Any(p => p.Remaining < 1 || p.EstimatedPercent >= 100))
            throw new Exception("Directory scan progress does not reflect the visited folders");
        try { await RepositoryDiscovery.ScanAsync(scanRoot, new CancellationToken(true)); throw new Exception("Folder scan ignored cancellation"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS recursive discovery of root, nested, linked, bare and same-name repositories, invalid gitfile and cancellation");
        Console.WriteLine("PASS cross-repository timeline and calendar source, inclusive local days, aliases with identical folder names, branches, deduplication, stash exclusion, selection, missing/empty repositories and cancellation");
    }

    private static void CheckCatalog(string scratch, string a, string b, string clone)
    {
        string? previous = Environment.GetEnvironmentVariable("FLUENTGIT_PROFILE");
        Environment.SetEnvironmentVariable("FLUENTGIT_PROFILE", Path.Combine(scratch, "settings"));
        try
        {
            var prefs = new ClientSettings { DeduplicateActivity = false };
            prefs.AddActivityRepository(a);
            prefs.AddActivityRepository(b);
            prefs.ActivityRepositories[a] = new("A", false, 8, "#123456", "team");
            prefs.MoveActivityRepository(b, a, false);
            prefs.RelinkActivityRepository(a, clone);
            prefs.Save();
            prefs = ClientSettings.Load();
            if (!prefs.ActivityRepositories.Keys.SequenceEqual([b, clone]) || prefs.ActivityRepositories[b].Group != "team" ||
                prefs.ActivityRepositories[clone] != new ActivityRepository("A", false, 8, "#123456", "team") ||
                !prefs.HiddenActivityRepositories.Contains(a) || prefs.DeduplicateActivity) throw new Exception("Activity preferences lost");
            prefs.RemoveActivityRepository(b);
            prefs.Save();
            prefs = ClientSettings.Load();
            if (!prefs.HiddenActivityRepositories.Contains(b) || prefs.ActivityRepositories.ContainsKey(b))
                throw new Exception("Removed project was not remembered");
            prefs.AddActivityRepository(b);
            if (prefs.HiddenActivityRepositories.Contains(b) || !prefs.ActivityRepositories[b].Selected)
                throw new Exception("Cannot explicitly add a removed repository");
            Console.WriteLine("PASS activity group, project order, relink, removal, re-add and settings persistence");
        }
        finally { Environment.SetEnvironmentVariable("FLUENTGIT_PROFILE", previous); }
    }

    private sealed class ScanObserver(Action<RepositoryScanProgress> report) : IProgress<RepositoryScanProgress>
    {
        public void Report(RepositoryScanProgress value) => report(value);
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
