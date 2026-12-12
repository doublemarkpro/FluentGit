using FluentGit.Core;
using FluentGit.Views;

internal static partial class Program
{
    private static async Task SafetyAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "save-safety"));
        string At(string name) => Path.Combine(repo.Root, name);
        await CommitFileAsync(repo, "main.c", "original");
        var paths = new[] { "main.c", "HAL.H", "ccs.ccxml", "说明.md", "Debug/ccs.obj", "secrets.json" };
        Directory.CreateDirectory(At("Debug"));
        foreach (var name in paths) File.WriteAllText(At(name), "content\n");
        File.WriteAllText(At("unselected.txt"), "unselected");
        var state = await repo.SnapshotAsync();
        var project = await repo.DetectProjectAsync(state);
        var review = await repo.ReviewSimpleSaveAsync(state, paths, project);
        Check(review.Files.Count == 6 && review.Files.Select(f => f.Group).Distinct().Count() == 6 &&
            review.Skipped == 1 && review.Files.Count(f => f.Warning != null) == 2,
            "review groups source, header, TI configuration, docs, output and other files and identifies risky paths");
        await ExpectAsync<ArgumentException>(() => repo.ReviewSimpleSaveAsync(state, [], project));
        await ExpectAsync<InvalidOperationException>(() => repo.ReviewSimpleSaveAsync(state, ["../outside"], project));
        var another = await GitRepository.InitAsync(Path.Combine(scratch, "another-safety"));
        await ExpectAsync<InvalidOperationException>(() => another.SaveReviewedAsync(review, "foreign review"));
        DateTime stamp = File.GetLastWriteTimeUtc(At("main.c"));
        File.WriteAllText(At("main.c"), "changed\n");
        File.SetLastWriteTimeUtc(At("main.c"), stamp);
        await ExpectAsync<InvalidOperationException>(() => repo.SaveReviewedAsync(review, "obsolete"));
        Check((await repo.SnapshotAsync()).Changes.All(f => !f.Staged),
            "same-size edits preserving timestamps invalidate review without staging selected files");
        var fresh = await repo.ReviewSimpleSaveAsync(state, ["main.c", "说明.md"], project);
        await repo.SaveReviewedAsync(fresh, "only two");
        Check((await repo.SnapshotAsync()).Changes.Count == 5, "review saves only selected work");
        File.Delete(At("说明.md"));
        var deleted = await repo.ReviewSimpleSaveAsync(await repo.SnapshotAsync(), ["说明.md"], project);
        Check(deleted.Files.Single() is { Bytes: 0, Warning: not null }, "review calls out deletions");
        File.WriteAllText(At(".gitignore"), "*.c\n*.tmp\n!keep.tmp\n");
        File.WriteAllText(At("中文 data.tmp"), "sample");
        Check(await repo.ExplainIgnoreAsync("中文 data.tmp") is { Ignored: true, Source: ".gitignore", Line: 2, Pattern: "*.tmp" },
            "ignore inspector reports source, line and pattern for Unicode paths");
        Check(await repo.ExplainIgnoreAsync("keep.tmp") is { Ignored: false, Pattern: "!keep.tmp" } &&
            await repo.ExplainIgnoreAsync("main.c") is { Ignored: false, Tracked: true, Pattern: "*.c" } &&
            await repo.ExplainIgnoreAsync("HAL.H") is { Ignored: false, Pattern: null },
            "ignore inspector differentiates negation, tracked files and unmatched paths");
        await ExpectAsync<ArgumentException>(() => repo.ExplainIgnoreAsync("../other"));
        await repo.IgnoreLocalAsync(["HAL.H"], false);
        var local = await repo.ExplainIgnoreAsync("HAL.H");
        await repo.RestoreLocalRuleAsync(local.Pattern!);
        Check(local.Ignored && local.Source!.EndsWith("exclude") && !(await repo.ExplainIgnoreAsync("HAL.H")).Ignored &&
            File.Exists(At("HAL.H")), "local ignore explanation and undo leave the source on disk");
        await repo.CaptureLocalSnapshotAsync();
        var snapshot = (await repo.LocalSnapshotsAsync()).Single();
        File.WriteAllText(At("HAL.H"), "newer\n");
        var restore = await repo.ReviewSnapshotFileAsync(snapshot, "HAL.H");
        File.WriteAllText(At("HAL.H"), "newest\n");
        await ExpectAsync<InvalidOperationException>(() => repo.RestoreDiscardAsync(restore));
        await repo.RestoreDiscardAsync(await repo.ReviewSnapshotFileAsync(snapshot, "HAL.H"));
        var backup = (await repo.DiscardHistoryAsync()).Single();
        await repo.RestoreDiscardAsync(await repo.ReviewRestoreAsync(backup));
        Check(File.ReadAllText(At("HAL.H")) == "newest\n", "undo rejects stale preview and can reverse a snapshot restoration");

        string FileText(string side) => side + "\n1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n" + side;
        await CommitFileAsync(another, "merge.c", FileText("base"));
        await another.CreateBranchAsync("feature", checkout: true);
        await CommitFileAsync(another, "merge.c", FileText("theirs"));
        await another.CheckoutAsync("main");
        await CommitFileAsync(another, "merge.c", FileText("ours"));
        await ExpectAsync<GitException>(() => another.MergeAsync("feature"));
        var original = await another.ReadConflictTextAsync("merge.c");
        var editor = new ChangesConflict(original);
        Check(editor.Blocks.Count == 2 && editor.Blocks.All(b => b.Ancestor?.Trim() == "base"),
            "guided merge finds both conflicts with their common base");
        editor.Blocks[0].Resolution = editor.Blocks[0].Ours;
        await ExpectAsync<InvalidOperationException>(() => Task.FromResult(editor.ResolvedBytes()));
        editor.Blocks[1].Resolution = editor.Blocks[1].Theirs;
        await another.ResolveTextAsync("merge.c", original, editor.ResolvedBytes());
        Check((await another.SnapshotAsync()).Changes.All(f => !f.Conflict) && editor.Preview().StartsWith("ours") &&
            editor.Preview().TrimEnd().EndsWith("theirs"), "guided resolution requires every block before staging");
    }
}
