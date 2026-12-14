using System.Diagnostics;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task Main(string[] args)
    {
        var scratch = Directory.CreateTempSubdirectory("FluentGit-smoke-");
        try
        {
            IsolateGit(scratch.FullName);
            bool full = !args.Any(a => a.EndsWith("-only", StringComparison.Ordinal));
            if (full || args.Contains("--v28-only")) await TraceAcceptanceAsync(scratch.FullName);
            if (args.Contains("--v28-only")) return;
            if (full || args.Contains("--v25-only"))
            {
                await SafetyAsync(scratch.FullName);
                await TemplatesAsync(scratch.FullName);
                await EncodingSurveyAsync(scratch.FullName);
            }
            if (args.Contains("--v25-only")) return;
            if (full || args.Contains("--v26-only"))
            {
                await ProductsAsync(scratch.FullName);
                await ProductActionsAsync(scratch.FullName);
            }
            if (args.Contains("--v26-only")) return;
            if (full || args.Contains("--v27-only"))
            {
                await BuildMatrixAsync(scratch.FullName);
                await FirmwareCompareAsync(scratch.FullName);
                await MemoryAnalysisAsync(scratch.FullName);
                await DeliveryAsync(scratch.FullName);
            }
            if (args.Contains("--v27-only")) return;
            if (args.Contains("--release-only")) { await ReleaseAcceptance.RunAsync(); return; }
            if (args.Contains("--benchmark-only")) { await BenchmarkAsync(scratch.FullName); return; }
            if (full || args.Contains("--performance-only"))
            {
                await LayoutAsync(scratch.FullName);
                await PerformanceAsync(scratch.FullName);
            }
            if (args.Contains("--performance-only")) return;
            if (full || args.Contains("--v23-only"))
            {
                await EngineeringAsync(scratch.FullName);
                await EasyAsync(scratch.FullName);
                await ProfessionalAsync(scratch.FullName);
                await Workspace23Async(scratch.FullName);
                await WorkbookAsync(scratch.FullName);
            }
            if (args.Contains("--v23-only")) return;
            bool preview = full || args.Contains("--preview-only");
            if (preview || args.Contains("--restore-only"))
                await DiscardRestoreAsync(scratch.FullName);
            if (args.Contains("--restore-only")) return;
            if (preview || args.Contains("--versions-only"))
                await VersionSearchAsync(scratch.FullName);
            if (args.Contains("--versions-only")) return;
            if (preview || args.Contains("--batch-only"))
                await BatchFetchAsync(scratch.FullName);
            if (args.Contains("--batch-only")) return;
            if (preview || args.Contains("--notes-only"))
                await FirmwareNotesAsync(scratch.FullName);
            if (args.Contains("--notes-only")) return;
            if (args.Contains("--preview-only")) return;
            if (full || args.Contains("--sync-only") || args.Contains("--phase-only"))
                await SimpleSyncAsync(scratch.FullName);
            if (args.Contains("--sync-only")) return;
            if (full || args.Contains("--phase-only"))
            {
                await DashboardAsync(scratch.FullName);
                await ReportsAsync(scratch.FullName);
                await FirmwareAsync(scratch.FullName);
            }
            if (args.Contains("--phase-only")) return;
            await DiscardFileAsync(Path.Combine(scratch.FullName, "discard"));
            if (args.Contains("--discard-only")) return;
            await LegacyFilesAsync(scratch.FullName);
            if (args.Contains("--legacy-only")) return;
            await ImportAsync(scratch.FullName);
            if (args.Contains("--import-only")) return;
            await AttributeRulesAsync(scratch.FullName);
            await SimpleModeAsync(scratch.FullName);
            if (args.Contains("--simple-only")) return;
            await ReleaseAcceptance.RunAsync();
            await DevelopmentActivityAcceptance.RunAsync(scratch.FullName);
            await CheckSourceHighlightingAsync();
            await MonitorChangesAsync(scratch.FullName);
            await InspectionAcceptance.RunAsync(scratch.FullName, args.Contains("--public-github"));
            await IndexAndHistoryAsync(Path.Combine(scratch.FullName, "中文 工作区"));
            await MergeAndRemoteAsync(scratch.FullName);
            await InteractiveRebaseAsync(Path.Combine(scratch.FullName, "interactive"));
            await ChangesAcceptance.RunAsync(scratch.FullName);
            await CustomActionsAcceptance.RunAsync(scratch.FullName);
            await WorktreeAcceptance.RunAsync(scratch.FullName);
            await HostedAcceptance.RunAsync(scratch.FullName);
            await HistoryAcceptance.RunAsync(scratch.FullName);
            Console.WriteLine("All FluentGit smoke checks passed.");
        }
        finally
        {
            // Git marks some object files read-only on Windows.
            foreach (var file in scratch.EnumerateFiles("*", new EnumerationOptions
                     { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                if (file.IsReadOnly) file.IsReadOnly = false;
            scratch.Delete(recursive: true);
        }
    }

    private static async Task CheckSourceHighlightingAsync()
    {
        const string code = "/* 😀 start\n   中文 */\nconst char *label = \"value\";\nint main() { return 42; }";
        var spans = await FluentGit.Views.SourceHighlighting.ReadAsync("embedded/main.c", code, default);
        var styles = new[] { "中文", "value", "return", "42" }.Select(word =>
        {
            int start = code.IndexOf(word, StringComparison.Ordinal);
            return spans.Single(s => s.Start <= start && start < s.Start + s.Length).Colors;
        }).ToArray();
        Check(styles.Distinct().Count() >= 3 && styles.All(s => s.Light != null && s.Dark != null),
            "C preview colors multiline comments, strings, keywords and literals in both themes at UTF-16 offsets");
        var xml = await FluentGit.Views.SourceHighlighting.ReadAsync("project.ewp", "<project id=\"mcu\"/>", default);
        Check(xml.Any(s => s.Start <= 1 && s.Start + s.Length > 1), "IAR project files use the XML grammar");
        Check((await FluentGit.Views.SourceHighlighting.ReadAsync("notes.txt", code, default)).Count == 0,
            "plain text keeps source intact without syntax spans");
        await ExpectAsync<OperationCanceledException>(() => FluentGit.Views.SourceHighlighting.ReadAsync("main.c", code, new CancellationToken(true)));
    }

    private static void IsolateGit(string scratch)
    {
        // Changes here apply only to this process and its Git children.
        foreach (string key in Environment.GetEnvironmentVariables().Keys)
            if (key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)) Environment.SetEnvironmentVariable(key, null);
        var empty = Directory.CreateDirectory(Path.Combine(scratch, "empty")).FullName;
        var excludes = Path.Combine(scratch, "empty-patterns").Replace('\\', '/');
        File.WriteAllText(excludes, "");
        var config = Path.Combine(scratch, "test.gitconfig");
        File.WriteAllText(config, $"""
            [user]
                name = FluentGit Smoke
                email = test@example.invalid
            [init]
                defaultBranch = main
            [core]
                autocrlf = false
                hooksPath = "{empty.Replace('\\', '/')}"
                excludesFile = "{excludes}"
                attributesFile = "{excludes}"
            [protocol]
                allow = never
            [protocol "file"]
                allow = always
            [credential]
                helper =
            """);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        Environment.SetEnvironmentVariable("GIT_ATTR_NOSYSTEM", "1");
        Environment.SetEnvironmentVariable("GIT_TEMPLATE_DIR", empty);
    }

    private static async Task MonitorChangesAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "monitor"));
        await CommitFileAsync(repo, "tracked.txt", "base");
        var linkedPath = Path.Combine(scratch, "linked monitor");
        await repo.CreateWorktreeAsync(linkedPath, "HEAD", WorktreeMode.Detached);
        var linked = await GitRepository.OpenAsync(linkedPath);
        using var monitor = linked.WatchChanges();
        var start = monitor.Version;
        var cookies = Directory.CreateDirectory(Path.Combine(repo.Root, ".git", "fsmonitor--daemon", "cookies"));
        var cookie = Path.Combine(cookies.FullName, "12345-1");
        File.WriteAllText(cookie, "");
        File.Delete(cookie);
        await linked.SnapshotAsync();
        await linked.HistoryAsync();
        await Task.Delay(150);
        Check(monitor.Available && monitor.Version == start, "reading history and status, including fsmonitor cookies, leaves the monitor idle");
        File.AppendAllText(Path.Combine(linkedPath, "tracked.txt"), "edit");
        await WaitForChangeAsync(() => monitor.Version.Worktree != start.Worktree);
        Check(monitor.Version.References == start.References, "editing a file leaves commit history valid");
        await repo.CreateBranchAsync("external-branch");
        await WaitForChangeAsync(() => monitor.Version.References != start.References);
        Check((await linked.SnapshotAsync()).Branches.Any(b => b.Name == "external-branch"), "linked worktree observes external changes to shared references");

        static async Task WaitForChangeAsync(Func<bool> changed)
        {
            var timeout = Stopwatch.StartNew();
            while (!changed() && timeout.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(25);
            if (!changed()) throw new TimeoutException("Repository watcher missed a filesystem change.");
        }
    }

    private static async Task DiscardFileAsync(string path)
    {
        var repo = await GitRepository.InitAsync(path);
        const string name = "[甲] tracked.txt";
        var file = Path.Combine(path, name);
        await CommitFileAsync(repo, name, "committed");
        File.WriteAllText(file, "staged\n");
        await repo.StageAsync([name]);
        File.WriteAllText(file, "unstaged\n");
        var changed = (await repo.SnapshotAsync()).Changes.Single();
        var review = await repo.ReviewDiscardAsync(changed);
        var stamp = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "new edit\n");
        File.SetLastWriteTimeUtc(file, stamp);
        await ExpectAsync<InvalidOperationException>(() => repo.DiscardAsync(review));
        Check(File.ReadAllText(file) == "new edit\n", "discard refuses same-size, same-timestamp external edits");
        await repo.StageAsync([name]);
        File.WriteAllText(file, "unstaged\n");
        await ExpectAsync<InvalidOperationException>(() => repo.DiscardAsync(review));
        Check(!repo.HasDiscardCopies() && File.ReadAllText(file) == "unstaged\n",
            "discard refuses replaced index content even if the worktree and status match");
        File.WriteAllText(file, "staged\n");
        await repo.StageAsync([name]);
        File.WriteAllText(file, "unstaged\n");
        await repo.DiscardAsync(review);
        Check(repo.HasDiscardCopies() && File.ReadAllText(Directory.GetFiles(repo.DiscardFolder, "*", SearchOption.AllDirectories).Single()) == "unstaged\n",
            "discard keeps original worktree bytes outside the index");
        Check(File.ReadAllText(file) == "staged\n" && (await repo.SnapshotAsync()).Changes.Single().Staged, "discard restores from index");
        await ExpectAsync<InvalidOperationException>(() => repo.DiscardAsync(review));
        File.Delete(file);
        await repo.DiscardAsync(await repo.ReviewDiscardAsync((await repo.SnapshotAsync()).Changes.Single()));
        Check(File.ReadAllText(file) == "staged\n", "restore a missing tracked file");
        File.Delete(file);
        Directory.CreateDirectory(file);
        var inner = Path.Combine(file, "keep.txt");
        File.WriteAllText(inner, "keep");
        var deletion = (await repo.SnapshotAsync()).Changes.Single(f => f.Path == name);
        await ExpectAsync<InvalidOperationException>(() => repo.ReviewDiscardAsync(deletion));
        Check(File.Exists(inner), "existing directory is never overwritten");
        var temp = Path.Combine(path, "remove.txt");
        File.WriteAllText(temp, "remove");
        var untracked = (await repo.SnapshotAsync()).Changes.Single(f => f.Path == "remove.txt");
        var pending = await repo.ReviewDiscardAsync(untracked);
        File.WriteAllText(temp, "second version");
        await ExpectAsync<InvalidOperationException>(() => repo.DiscardAsync(pending));
        Check(File.ReadAllText(temp) == "second version", "discard protects untracked files edited during confirmation");
        pending = await repo.ReviewDiscardAsync(untracked);
        await repo.StageAsync(["remove.txt"]);
        await ExpectAsync<InvalidOperationException>(() => repo.DiscardAsync(pending));
        await repo.UnstageAsync(["remove.txt"]);
        await repo.DiscardAsync(await repo.ReviewDiscardAsync((await repo.SnapshotAsync()).Changes.Single(f => f.Path == "remove.txt")));
        Check(!File.Exists(temp) && File.Exists(inner) &&
            File.ReadAllText(Directory.GetFiles(repo.DiscardFolder, "remove.txt", SearchOption.AllDirectories).Single()) == "second version",
            "discard one selected untracked file with local recovery");
        var bin = Path.Combine(path, "..", "mock-recycled.txt");
        File.WriteAllText(temp, "third version");
        await repo.DiscardAsync(await repo.ReviewDiscardAsync(untracked), original =>
        {
            Check(Directory.EnumerateFiles(repo.DiscardFolder, "remove.txt", SearchOption.AllDirectories)
                .Any(p => File.ReadAllText(p) == "third version"), "backup completes before recycling");
            File.Move(original, bin);
        });
        Check(!File.Exists(temp) && File.ReadAllText(bin) == "third version", "recycle callback receives the reviewed file");
    }

    private static async Task IndexAndHistoryAsync(string path)
    {
        var repo = await GitRepository.InitAsync(path);
        var initial = await repo.SnapshotAsync();
        Check(!initial.HasHead && initial.Branch == "main" && (await repo.HistoryAsync()).Count == 0, "empty repository");

        const string file = "[甲] 文件.txt", renamed = "-新名称.txt";
        File.WriteAllText(Path.Combine(path, file), "first\nsecond\n");
        var change = (await repo.SnapshotAsync()).Changes.Single();
        Check(change.Path == file && change.Unstaged && !change.Staged, "literal Unicode path");
        var patch = await repo.WorkingDiffAsync(file, false);
        await repo.StagePatchAsync(patch);
        Check((await repo.WorkingDiffAsync(file, true)).Contains("+first"), "untracked patch staging");
        await repo.UnstageAsync([file]);
        Check((await repo.SnapshotAsync()).Changes.Single().IndexStatus == '?', "unstage before first commit");
        await repo.StageAsync([file]);
        await repo.CommitAsync("first\n\n提交正文");
        var root = (await repo.HistoryAsync()).Single();
        Check(root.Body == "提交正文" && (await repo.CommitFilesAsync(root.Hash)).Single().Path == file, "root commit and file list");
        Check((await repo.CommitDiffAsync(root.Hash, file)).Contains("+first") &&
            (await repo.FileTextAsync(root.Hash, file)).StartsWith("first") && (await repo.BlameAsync(file)).Contains("second"), "root diff, blob and blame");

        File.Move(Path.Combine(path, file), Path.Combine(path, renamed));
        await repo.StageAsync([file, renamed]);
        Check((await repo.SnapshotAsync()).Changes.Single().OriginalPath == file, "rename status");
        await repo.UnstageAsync([renamed]);
        Check((await repo.SnapshotAsync()).Changes.Count == 2, "unstage both rename paths");
        await repo.StageAsync([file, renamed]);
        await repo.CommitAsync("rename");
        Check((await repo.HistoryAsync("HEAD", file: renamed)).Count == 2 &&
            (await repo.CommitDiffAsync("HEAD", renamed)).Contains("rename from"), "follow renames");
        var between = await repo.CompareAsync(root.Hash, "HEAD");
        Check(between.Files.Single().OriginalPath == file && (await repo.ComparisonDiffAsync(between, between.Files[0])).Contains("rename to"), "compare pinned versions across a rename");
        var summary = await repo.SummaryAsync();
        Check((await repo.TreeAsync("HEAD", "")).Single().Name == renamed && summary.Commits == 2 &&
            summary.Authors.Single().Count == 2 && (await repo.ReflogAsync()).First().Hash == between.RightHash, "tree, summary and reflog agree on the repository");

        File.AppendAllText(Path.Combine(path, renamed), "third\n");
        await repo.StashAsync("储藏");
        var stash = (await repo.SnapshotAsync()).Stashes.Single();
        await repo.ApplyStashAsync(stash.Name, pop: true);
        patch = await repo.WorkingDiffAsync(renamed, false);
        await repo.StagePatchAsync(patch);
        await repo.StagePatchAsync(patch, reverse: true);
        Check((await repo.SnapshotAsync()).Changes.Single().Unstaged, "stash and reverse patch");
        byte[] bytes = [0xff, 0xd8, 0, 0x45, 0x4a, 0xff, 0xd9];
        File.WriteAllBytes(Path.Combine(path, "图.jpg"), bytes);
        await repo.StageAsync(["图.jpg"]);
        await repo.CommitAsync("add image");
        Check((await repo.ImageBytesAsync("HEAD", "图.jpg"))!.SequenceEqual(bytes) &&
            await repo.ImageBytesAsync("HEAD~", "图.jpg") is null, "blob fidelity and missing image side");
    }

    private static async Task MergeAndRemoteAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "merge"));
        await CommitFileAsync(repo, "one", "base");
        await repo.CreateBranchAsync("topic", checkout: true);
        File.Delete(Path.Combine(repo.Root, "one"));
        await repo.StageAsync(["one"]);
        await repo.CommitAsync("delete");
        await repo.CheckoutAsync("main");
        await CommitFileAsync(repo, "one", "ours");
        await ExpectAsync<GitException>(() => repo.MergeAsync("topic"));
        var state = await repo.SnapshotAsync();
        Check(state.Operation == "merge" && state.Changes.Single().Conflict, "modify/delete conflict");
        await repo.AbortAsync();
        await ExpectAsync<GitException>(() => repo.MergeAsync("topic"));
        await repo.ResolveAsync("one", ours: false);
        await repo.ContinueAsync();
        var merge = (await repo.HistoryAsync("HEAD")).First();
        Check(merge.Parents.Count == 2 && (await repo.CommitDiffAsync(merge.Hash, "one")).Contains("-ours"), "take deleted side and first-parent merge diff");

        var bare = Path.Combine(scratch, "remote.git");
        await CliAsync(scratch, "init", "--bare", bare);
        await repo.AddRemoteAsync("origin", scratch);
        await repo.SetRemoteUrlAsync("origin", bare);
        Check(await repo.RemoteUrlAsync("origin") == bare, "edit the configured remote URL");
        await repo.RenameBranchAsync("topic", "archived/topic");
        Check((await repo.SnapshotAsync()).Branches.Any(b => b.Name == "archived/topic"), "rename a local branch");
        await repo.PushAsync("origin", setUpstream: true);
        var clone = await GitRepository.CloneAsync(bare, Path.Combine(scratch, "clone"));
        await CommitFileAsync(repo, "remote", "new remote tip");
        await repo.PushAsync();
        await clone.FetchAsync();
        await clone.PullAsync();
        Check((await clone.SnapshotAsync()).Branches.Any(b => b.Current && b.Upstream == "origin/main") &&
            (await clone.HeadMessageAsync()) == "new remote tip", "clone, fetch, tracking push and pull");
        var linked = Path.Combine(scratch, "linked");
        await CliAsync(clone.Root, "worktree", "add", "-b", "linked", linked, "main");
        Check((await (await GitRepository.OpenAsync(linked)).SnapshotAsync()).Branch == "linked", "linked worktree");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ExpectAsync<OperationCanceledException>(() => clone.HistoryAsync(cancellationToken: cancelled.Token));
    }

    private static async Task InteractiveRebaseAsync(string path)
    {
        var repo = await GitRepository.InitAsync(path);
        foreach (var value in new[] { "one", "two", "three", "four", "five", "six" })
            await CommitFileAsync(repo, value, value);
        var commits = (await repo.HistoryAsync("HEAD")).Reverse().ToArray();
        var head = commits[^1].Hash;
        const string message = "保留 ' $(example)\n\n正文";
        await repo.InteractiveRebaseAsync("main", head, [
            new(commits[1].Hash, RebaseAction.Reword, message),
            new(commits[0].Hash, RebaseAction.Fixup),
            new(commits[2].Hash, RebaseAction.Squash),
            new(commits[3].Hash, RebaseAction.Drop),
            new(commits[4].Hash, RebaseAction.Edit),
            new(commits[5].Hash, RebaseAction.Pick)]);
        var edit = await repo.SnapshotAsync();
        Check(edit.Operation == "rebase" && edit.RebaseEdit && await repo.HeadMessageAsync() == "five", "root rebase edit stop");
        await repo.CommitAsync("five edited", amend: true);
        await repo.ContinueAsync();
        var updated = (await repo.HistoryAsync("HEAD")).Reverse().ToArray();
        Check(updated.Length == 3 && updated[0].Subject == "保留 ' $(example)" && updated[0].Body.Contains("正文") &&
            updated[0].Body.Contains("three") && !updated[0].Body.Contains("one") && updated[1].Subject == "five edited" &&
            !File.Exists(Path.Combine(path, "four")), "reorder, reword, squash, fixup, drop and edit");
        await ExpectAsync<GitException>(() => repo.InteractiveRebaseAsync("main", head, [new(updated[^1].Hash, RebaseAction.Edit)]));
        await repo.InteractiveRebaseAsync("main", updated[^1].Hash, [new(updated[^1].Hash, RebaseAction.Edit)]);
        await repo.AbortAsync();
        Check((await repo.HistoryAsync("HEAD")).First().Hash == updated[^1].Hash && (await repo.SnapshotAsync()).Operation == null,
            "stale plan rejection and rebase abort");
    }

    private static async Task CommitFileAsync(GitRepository repo, string path, string value)
    {
        await File.WriteAllTextAsync(Path.Combine(repo.Root, path), value + "\n");
        await repo.StageAsync([path]);
        await repo.CommitAsync(value);
    }

    private static async Task CliAsync(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var command = Process.Start(start)!;
        await command.WaitForExitAsync();
        if (command.ExitCode != 0) throw new Exception($"git {args[0]} exited with {command.ExitCode}.");
    }

    private static async Task ExpectAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Failed: " + label);
        Console.WriteLine("PASS " + label);
    }
}
