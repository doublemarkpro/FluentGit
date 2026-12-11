using FluentGit.Core;

internal static class HistoryAcceptance
{
    public static async Task RunAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "history-acceptance"));
        async Task<string> Commit(string path, string text)
        {
            var file = Path.Combine(repo.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, text);
            await repo.StageAsync([path]);
            await repo.CommitAsync(text);
            return await repo.ResolveCommitAsync("HEAD");
        }

        const string nested = "目录/内层/更改.txt";
        var root = await Commit(nested, "initial");
        await repo.CreateTagAsync("base");
        await Commit("other.txt", "unrelated");
        await Commit(nested, "nested");
        await repo.CreateBranchAsync("side", checkout: true);
        var side = await Commit("topic.txt", "side only");
        await repo.CheckoutAsync("main");
        await Commit("main.txt", "main only");
        await repo.MergeAsync("side");
        var merged = await repo.ResolveCommitAsync("HEAD");

        var branchPair = await repo.CompareAsync(side, "HEAD^1");
        Check(branchPair.Files.Any(f => f.Path == "topic.txt" && f.Status == "D") &&
            branchPair.Files.Any(f => f.Path == "main.txt" && f.Status == "A"),
            "comparison follows selection direction across divergent branches");

        var folder = await repo.HistoryAsync("main", file: "目录", directory: true);
        Check(folder.Select(c => c.Subject).SequenceEqual(["nested", "initial"]), "recursive directory history");
        Check(folder.All(c => c.Committer.Length != 0 && c.CommitterDate != default), "committer identity and timestamp");
        var firstParent = await repo.HistoryAsync("main", firstParent: true);
        Check(firstParent.All(c => c.Hash != side) && firstParent[0].Parents.Count == 2, "first-parent history retains merge metadata");
        Check((await repo.HistoryAsync(includeTags: false)).All(c => !c.Refs.Contains("tag: base")), "tag decorations can be hidden");
        var complete = await repo.HistoryAsync("main");
        var folded = CommitGraphFold.Visible(complete, c => c.Hash == merged);
        Check(folded.Any(c => c.Hash == root) && folded.All(c => c.Hash != side) && folded.Any(c => c.Hash == merged), "merge side folds");
        var secondTip = complete[0] with { Hash = "another-tip", Parents = [side] };
        Check(CommitGraphFold.Visible(new[] { secondTip }.Concat(complete).ToList(), c => c.Hash == merged).Any(c => c.Hash == side),
            "a different reachable tip retains shared ancestry");

        const string untracked = "未跟踪 [1].txt";
        await File.WriteAllTextAsync(Path.Combine(repo.Root, untracked), "older payload");
        await repo.StashAsync("older");
        Check(!File.Exists(Path.Combine(repo.Root, untracked)), "full stash takes untracked files out of the working tree");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "other.txt"), "newer payload");
        await repo.StashAsync("newer");
        var oldHash = await repo.ResolveCommitAsync("stash@{1}");
        var newHash = await repo.ResolveCommitAsync("stash@{0}");
        var graph = await repo.HistoryAsync();
        Check(graph.Single(c => c.Hash == oldHash).Refs.Contains("stash@{1}") &&
            graph.Single(c => c.Hash == newHash).Refs.Contains("stash@{0}"), "all stash reflog entries are labeled");
        Check((await repo.StashFilesAsync(oldHash)).Any(f => f.Path == untracked && f.Status == "A"), "untracked stash file");
        var source = await repo.StashFileRevisionAsync(oldHash, untracked);
        Check((await repo.CommitDiffAsync(source, untracked)).Contains("+older payload"), "untracked stash diff");
        Check((await repo.HistoryAsync(includeStashes: false)).All(c => c.Hash != oldHash && c.Hash != newHash), "hidden stash graph");

        var lost = await Commit("lost.txt", "reflog only");
        await repo.ResetToAsync(merged, HistoryResetMode.Soft);
        Check((await repo.SnapshotAsync()).Changes.Single().Staged, "soft reset preserves staged tree");
        await repo.ResetToAsync(merged, HistoryResetMode.Mixed);
        Check((await repo.SnapshotAsync()).Changes.Single().IndexStatus == '?', "mixed reset keeps file on disk");
        await repo.ResetToAsync(lost, HistoryResetMode.Hard);
        await repo.ResetToAsync(merged, HistoryResetMode.Hard);
        Check(!File.Exists(Path.Combine(repo.Root, "lost.txt")), "hard reset restores tracked worktree");
        Check((await repo.HistoryAsync()).All(c => c.Hash != lost) &&
            (await repo.HistoryAsync(includeReflog: true, includeStashes: false)).Any(c => c.Hash == lost), "reflog includes otherwise unreachable commit");
        Check((await repo.HistoryAsync(includeReflog: true, includeStashes: false)).All(c => c.Hash != newHash && c.Hash != oldHash),
            "hidden stashes stay hidden with reflog history enabled");

        var candidates = new List<string> { merged };
        foreach (var n in Enumerable.Range(1, 6)) candidates.Add(await Commit("test-version", n.ToString()));
        await repo.StartBisectAsync(candidates[0], candidates[^1]);
        var checking = await repo.BisectStateAsync() ?? throw new Exception("bisect not detected");
        await repo.MarkBisectAsync(BisectMark.Skip, checking.CurrentHash);
        Check((await repo.BisectStateAsync())?.Log.Contains("git bisect skip") == true, "bisect skip");
        await repo.EndBisectAsync();
        await repo.StartBisectAsync(candidates[0], candidates[^1]);
        var identified = false;
        for (var i = 0; i < 6; i++)
        {
            checking = await repo.BisectStateAsync() ?? throw new Exception("bisect lost");
            var version = candidates.IndexOf(checking.CurrentHash);
            Check(version >= 0, "bisect picks an in-range commit");
            var output = await repo.MarkBisectAsync(version < 3 ? BisectMark.Good : BisectMark.Bad, checking.CurrentHash);
            if (output.StartsWith(candidates[3], StringComparison.Ordinal)) { identified = true; break; }
        }
        Check(identified, "bisect identifies first bad revision");
        await repo.EndBisectAsync();
        Check(!repo.IsBisecting && (await repo.SnapshotAsync()).Branch == "main" &&
            await repo.ResolveCommitAsync("HEAD") == candidates[^1], "bisect restores the starting branch");
        Check(await repo.ResolveCommitAsync("base") == root, "tag quick navigation");
        var addition = await Commit("needle.txt", "word [Alpha].1 value\nunchanged");
        await Commit("needle.txt", "word [Alpha].1 value\nmodified other line");
        var removal = await Commit("needle.txt", "word AlphaZ1 value\nmodified other line");
        var searchPage = await repo.HistoryAsync("HEAD");
        var changedText = await repo.FindChangedTextAsync(searchPage, "[alpha].1");
        Check(changedText.SetEquals([addition, removal]), "literal case-insensitive search matches added/deleted lines and excludes context");
        Check((await repo.FindChangedTextAsync(searchPage, "[alpha].1", "目录")).Count == 0, "changed-line search respects path scope");
        const string before = "old + shared(old, 这里, old, 😀)";
        const string after = "new + shared(old, 那里, old, 😊)";
        var ranges = DiffTokens.Compare(before, after);
        Check(ranges.Removed.Select(s => before.Substring(s.Start, s.Length)).SequenceEqual(["old", "这里", "😀"]) &&
            ranges.Added.Select(s => after.Substring(s.Start, s.Length)).SequenceEqual(["new", "那里", "😊"]),
            "token ranges preserve repeated words, punctuation, Chinese and surrogate pairs");
        Check(DiffTokens.Compare("identical", "identical").Added.Count == 0, "identical lines have no inline marks");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "other.txt"), "index");
        await repo.StageAsync(["other.txt"]);
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "other.txt"), "worktree");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, untracked), "excluded");
        await repo.SaveStashAsync("keep index", includeUntracked: false, keepIndex: true);
        var kept = (await repo.SnapshotAsync()).Changes.Single(f => f.Path == "other.txt");
        Check(kept.Staged && !kept.Unstaged && File.ReadAllText(Path.Combine(repo.Root, "other.txt")) == "index", "keep-index stash");
        Check(File.Exists(Path.Combine(repo.Root, untracked)), "tracked-only stash preserves untracked files");
        var baseHash = await repo.ResolveCommitAsync("HEAD");
        await Commit("[a].txt", "literal name");
        var targetHash = await Commit("a.txt", "similar name");
        var literalPair = await repo.CompareAsync(baseHash, targetHash);
        var literalPatch = await repo.ComparisonDiffAsync(literalPair, literalPair.Files.Single(f => f.Path == "[a].txt"));
        Check(literalPatch.Contains("+literal name") && !literalPatch.Contains("+similar name"),
            "selecting a filename with brackets only shows that file's comparison");
        await GraphReferenceVisibilityAsync(scratch);
        await LineHistoryAcceptanceAsync(scratch);
        Console.WriteLine("History acceptance passed.");
    }

    private static async Task LineHistoryAcceptanceAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "hunk-history"));
        const string original = "目录/[甲] 原始.txt", renamed = "目录/[乙] 重命名.txt";
        var file = Path.Combine(repo.Root, original);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var text = string.Join('\n', Enumerable.Range(1, 12).Select(n => $"line {n}")) + "\n";
        async Task<string> CommitSnapshot(string content, string subject)
        {
            await File.WriteAllTextAsync(file, content);
            await repo.StageAsync([original]);
            await repo.CommitAsync(subject);
            return await repo.ResolveCommitAsync("HEAD");
        }
        var initial = await CommitSnapshot(text, "initial lines");
        text = text.Replace("line 4\n", "target version two\n", StringComparison.Ordinal);
        var change = await CommitSnapshot(text, "modify target");
        text = "new header\n" + text;
        var head = await CommitSnapshot(text, "shift target down");
        var trace = await repo.LineHistoryAsync(new(head, original, 5, 5));
        Check(trace.Select(c => c.Hash).SequenceEqual([change, initial]) && trace[0].Patch.Contains("+target version two"),
            "git log -L follows a shifted line and omits a commit changing only preceding text");
        var newPath = Path.Combine(repo.Root, renamed);
        File.Move(file, newPath);
        await File.WriteAllTextAsync(newPath, "stage-only one\nstage-only two\n" + text);
        await repo.StageAsync([original, renamed]);
        await File.WriteAllTextAsync(newPath, ("stage-only one\nstage-only two\n" + text).Replace("target version two", "unstaged edit"));
        var working = (await repo.SnapshotAsync()).Changes.Single(f => f.Path == renamed);
        var range = await repo.WorkingLineRangeAsync(working, false, 7, 7);
        Check(range == new GitLineRange(head, original, 5, 5) && (await repo.LineHistoryAsync(range!)).First().Hash == change,
            "unstaged selected line maps through staged insertion and rename to the committed path and line");
        Check(await repo.WorkingLineRangeAsync(working, false, 1, 1) == null, "index-only insertion correctly has no committed predecessor");
        Check(await repo.WorkingLineRangeAsync(working, true, 4, 6) == new GitLineRange(head, original, 4, 6),
            "staged hunk uses HEAD-side range and original filename");
    }

    private static async Task GraphReferenceVisibilityAsync(string scratch)
    {
        var source = await GitRepository.InitAsync(Path.Combine(scratch, "ref-visibility-source"));
        async Task<string> Append(string text)
        {
            await File.WriteAllTextAsync(Path.Combine(source.Root, "tracked"), text);
            await source.StageAsync(["tracked"]);
            await source.CommitAsync(text);
            return await source.ResolveCommitAsync("HEAD");
        }
        var common = await Append("common");
        await source.CreateBranchAsync("feature/甲", checkout: true);
        var feature = await Append("feature head");
        await source.CheckoutAsync("main");
        var main = await Append("main head");
        var repo = await GitRepository.CloneAsync(source.Root, Path.Combine(scratch, "ref-visibility-client"));
        await repo.CreateBranchAsync("feature/甲", "origin/feature/甲");
        await repo.CreateTagAsync("feature-label", feature);
        const string local = "refs/heads/feature/甲", remote = "refs/remotes/origin/feature/甲", group = "refs/remotes/origin/", tag = "refs/tags/feature-label";
        var choices = await repo.GraphFilterChoicesAsync();
        Check(new[] { local, remote, group, tag }.All(choices.Contains), "graph filter choices for branches, remote group and tag");
        async Task<IReadOnlyList<GitCommit>> Graph() => await repo.HistoryAsync(hiddenRefs: await repo.HiddenGraphRefsAsync());
        await repo.SetGraphVisibilityAsync(new Dictionary<string, bool> { [local] = false, [remote] = false });
        var alias = (await Graph()).Single(c => c.Hash == feature);
        Check(alias.Refs == "tag: feature-label", "independent visible tag keeps commit and hides only matching labels");
        await repo.SetGraphVisibilityAsync(new Dictionary<string, bool> { [tag] = false, [group] = false, [remote] = true });
        var hidden = await Graph();
        Check(hidden.Select(c => c.Hash).ToHashSet().SetEquals([main, common]), "hidden side branch preserves shared ancestors");
        var reopened = await GitRepository.OpenAsync(repo.Root);
        Check((await reopened.HiddenGraphRefsAsync()).SetEquals([local, tag, group]), "hidden graph refs persist on reopen");
        Check((await source.HiddenGraphRefsAsync()).Count == 0, "filters are local to this clone");
        await repo.SetGraphVisibilityAsync(new Dictionary<string, bool> { ["refs/heads/main"] = false });
        Check((await Graph()).Count == 0, "all hidden refs do not leak through symbolic HEAD or remote HEAD");
        await repo.CheckoutAsync(feature);
        Check((await Graph()).Select(c => c.Hash).ToHashSet().SetEquals([feature, common]), "detached HEAD stays reachable independently");
        await repo.CheckoutAsync("main");
        await repo.SetGraphVisibilityAsync(new Dictionary<string, bool> { [group] = true, [tag] = true, [local] = true, ["refs/heads/main"] = true });
        Check((await Graph()).Any(c => c.Hash == feature) && (await repo.HiddenGraphRefsAsync()).Count == 0, "restore graph visibility");
        var display = new GraphDisplaySettings { IncludeTags = false, IncludeStashes = false, IncludeReflog = true, FirstParent = true,
            DetailsCollapsed = true, VerticalHistory = true, FoldMerges = true, FoldExceptions = [common] };
        await repo.SaveGraphDisplayAsync(display);
        await repo.SetGraphVisibilityAsync(new Dictionary<string, bool> { [local] = false, [tag] = false });
        var linkedPath = Path.Combine(scratch, "ref-visibility-linked");
        await repo.CreateWorktreeAsync(linkedPath, "main", WorktreeMode.NewBranch, "graph-settings-check");
        var linked = await GitRepository.OpenAsync(linkedPath);
        Check((await linked.HiddenGraphRefsAsync()).Count == 0 && (await linked.ReadGraphDisplayAsync()).IncludeTags,
            "worktrees have independent graph defaults");
        await repo.CopyGraphDisplayToAsync(linked);
        var copied = await linked.ReadGraphDisplayAsync();
        Check(!copied.IncludeTags && !copied.IncludeStashes && copied.IncludeReflog && copied.FirstParent && copied.DetailsCollapsed && copied.VerticalHistory &&
            copied.FoldMerges && copied.FoldExceptions.SequenceEqual([common]) && (await linked.HiddenGraphRefsAsync()).SetEquals([local, tag]),
            "new worktree inherits visibility, folds and graph display settings");
        await linked.SetGraphVisibilityAsync(new Dictionary<string, bool> { [local] = true });
        await linked.SaveGraphDisplayAsync(new GraphDisplaySettings());
        Check((await reopened.HiddenGraphRefsAsync()).SetEquals([local, tag]) && (await reopened.ReadGraphDisplayAsync()).FirstParent,
            "subsequent linked-worktree changes leave original preferences intact");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("History acceptance failed: " + message);
        Console.WriteLine("PASS " + message);
    }
}
