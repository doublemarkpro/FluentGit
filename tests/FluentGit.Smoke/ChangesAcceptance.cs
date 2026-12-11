using System.Text;
using System.Diagnostics;
using FluentGit.Core;
using FluentGit.Views;

internal static class ChangesAcceptance
{
    internal static async Task RunAsync(string scratch)
    {
        var source = await GitRepository.InitAsync(Path.Combine(scratch, "patch source"));
        const string text = "说明 文档.txt", raw = "encoding.txt", binary = "image.bin", added = "新增 图.bin";
        byte[] initialRaw = [(byte)'a', 0xe9, 10];
        byte[] editedRaw = [(byte)'b', 0xe8, 10];
        byte[] initialBinary = [0, 1, 2, 3, 255];
        byte[] changedBinary = [0, 2, 255, 4, 6, 8];
        await File.WriteAllTextAsync(Path.Combine(source.Root, text), "base\n");
        await Put(source, raw, initialRaw); await Put(source, binary, initialBinary);
        await source.StageAsync([text, raw, binary]); await source.CommitAsync("patch base");
        var baseHash = (await source.HistoryAsync("HEAD")).Single().Hash;
        var target = await GitRepository.CloneAsync(source.Root, Path.Combine(scratch, "patch target"));
        var stashTarget = await GitRepository.CloneAsync(source.Root, Path.Combine(scratch, "stash target"));

        await File.WriteAllTextAsync(Path.Combine(source.Root, text), "index\n");
        await Put(source, binary, changedBinary);
        await source.StageAsync([text, binary]);
        await File.WriteAllTextAsync(Path.Combine(source.Root, text), "working\n");
        await Put(source, raw, editedRaw); await Put(source, added, changedBinary);
        await Put(source, "empty", []); await Put(source, "skip.txt", [55]);
        var state = await source.SnapshotAsync();
        var staged = await source.ExportWorkingPatchAsync(state.Changes.Where(f => f.Staged), true);
        var working = await source.ExportWorkingPatchAsync(state.Changes.Where(f => f.Unstaged && f.Path != "skip.txt"), false);
        Check(staged.Length > 0 && Encoding.ASCII.GetString(staged).Contains("GIT binary patch"), "binary staged patch");
        Check(!(await target.CheckPatchAsync(working)).CanApply, "working patch requires staged preimage");
        Check((await target.CheckPatchAsync(staged, true)).CanApply, "clean staged patch preflight");
        await target.ApplyPatchAsync(staged, true);
        Check((await target.SnapshotAsync()).Changes.All(f => f.Staged && !f.Unstaged), "index and worktree updated");
        Check((await target.CheckPatchAsync(working)).CanApply, "mixed selected working patch preflight");
        await target.ApplyPatchAsync(working);
        Check(await File.ReadAllTextAsync(Path.Combine(target.Root, text)) == "working\n" &&
            (await Read(target, raw)).SequenceEqual(editedRaw) && (await Read(target, added)).SequenceEqual(changedBinary) &&
            File.Exists(Path.Combine(target.Root, "empty")) && !File.Exists(Path.Combine(target.Root, "skip.txt")), "byte-exact selective import");
        Check(!(await target.CheckPatchAsync(working)).CanApply &&
            !(await target.CheckPatchAsync("invalid patch"u8.ToArray())).CanApply, "reject duplicate and malformed patch");
        var before = await target.SnapshotAsync();
        try { await target.ApplyPatchAsync(working); throw new Exception("duplicate unexpectedly applied"); }
        catch (GitException) { }
        Check(before.Changes.SequenceEqual((await target.SnapshotAsync()).Changes), "apply repeats preflight without partial writes");
        await source.StashAsync("patch test");
        var stash = await source.ExportStashPatchAsync("stash@{0}");
        await stashTarget.ApplyPatchAsync(stash);
        Check((await Read(stashTarget, added)).SequenceEqual(changedBinary) &&
            (await Read(stashTarget, raw)).SequenceEqual(editedRaw), "stash patch includes untracked and raw bytes");

        var empty = await GitRepository.InitAsync(Path.Combine(scratch, "root patch"));
        var rootPatch = await source.ExportCommitPatchAsync(baseHash);
        await empty.ApplyPatchAsync(rootPatch, true);
        Check((await Read(empty, binary)).SequenceEqual(initialBinary) && (await Read(empty, raw)).SequenceEqual(initialRaw),
            "root commit patch applies on unborn branch");
        await File.WriteAllTextAsync(Path.Combine(source.Root, text), "revision two\n");
        await source.StageAsync([text]); await source.CommitAsync("revision two");
        var tipPatch = await source.ExportCommitPatchAsync("HEAD");
        Check((await source.ExportRangePatchAsync(baseHash, "HEAD")).SequenceEqual(tipPatch),
            "revision range and commit patches agree");
        await PartialAddDeleteAsync(source);
        await ExternalToolsAsync(scratch);
    }

    private static async Task ExternalToolsAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "external tools"));
        var branch = (await repo.SnapshotAsync()).Branch;
        const string file = "中文 ; with spaces.txt", peer = "peer.txt";
        var disk = Path.Combine(repo.Root, file);
        var recorder = Path.Combine(repo.Root, ".git");
        await Configure("diff.tool", "recorder");
        await Configure("difftool.recorder.cmd", "cat \"$LOCAL\" > .git/fg-left && cat \"$REMOTE\" > .git/fg-right");
        await Configure("merge.tool", "recorder");
        await Configure("mergetool.recorder.cmd", "cat \"$REMOTE\" > \"$MERGED\"");
        await Configure("mergetool.recorder.trustExitCode", "true");
        await File.WriteAllTextAsync(disk, "base\n");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, peer), "base\n");
        await repo.StageAsync([file, peer]); await repo.CommitAsync("base");
        var first = (await repo.HistoryAsync("HEAD"))[0].Hash;
        await File.WriteAllTextAsync(disk, "index\n"); await repo.StageAsync([file]);
        await File.WriteAllTextAsync(disk, "working\n");
        var selected = (await repo.SnapshotAsync()).Changes.Single();
        await repo.ExternalWorkingDiffAsync(selected, staged: false);
        Check(Saw("index\n", "working\n"), "external diff receives index and worktree");
        await repo.ExternalWorkingDiffAsync(selected, staged: true);
        Check(Saw("base\n", "index\n"), "external staged diff receives HEAD and index");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "untracked.txt"), "new\n");
        await repo.ExternalWorkingDiffAsync((await repo.SnapshotAsync()).Changes.Single(f => f.Path == "untracked.txt"), staged: false);
        Check(Saw("", "new\n"), "external untracked diff receives empty preimage");
        await repo.ExternalRevisionDiffAsync(first, (await repo.CommitFilesAsync(first)).Single(f => f.Path == file));
        Check(Saw("", "base\n"), "external root-commit diff has no working-tree dependency");
        var snapshot = await repo.MaterializeRevisionFileAsync(first, file, Path.Combine(scratch, "readonly cache"));
        Check(File.ReadAllText(snapshot) == "base\n" && File.GetAttributes(snapshot).HasFlag(FileAttributes.ReadOnly) &&
            repo.WorkingEditorPath(file) == disk, "revision editor snapshot and working editor paths");

        await File.WriteAllTextAsync(Path.Combine(repo.Root, peer), "local\n");
        await repo.StageAsync([file, peer]); await repo.CommitAsync("local");
        await repo.ExternalRevisionDiffAsync("HEAD", (await repo.CommitFilesAsync("HEAD")).Single(f => f.Path == file));
        Check(Saw("base\n", "working\n"), "external revision diff scopes the selected parent and file");
        await repo.CreateBranchAsync("incoming", first, checkout: true);
        await File.WriteAllTextAsync(disk, "incoming\n");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, peer), "incoming peer\n");
        await repo.StageAsync([file, peer]); await repo.CommitAsync("incoming");
        var comparison = await repo.CompareAsync(branch, "incoming");
        await repo.ExternalComparisonDiffAsync(comparison, comparison.Files.Single(f => f.Path == file));
        Check(Saw("working\n", "incoming\n"), "external comparison uses the selected endpoints on divergent branches");

        await repo.CreateBranchAsync("review-files", "HEAD", checkout: true);
        const string renamed = "改名 [1].txt", added = "新文件.txt";
        File.Move(disk, Path.Combine(repo.Root, renamed));
        File.Delete(Path.Combine(repo.Root, peer));
        await File.WriteAllTextAsync(Path.Combine(repo.Root, added), "added\n");
        await repo.StageAsync([file, renamed, peer, added]);
        await repo.CommitAsync("rename, add and delete");
        comparison = await repo.CompareAsync("HEAD", "incoming");
        await repo.ExternalComparisonDiffAsync(comparison, comparison.Files.Single(f => f.OriginalPath == renamed));
        Check(Saw("incoming\n", "incoming\n"), "external comparison follows the original and new path of a rename");
        await repo.ExternalComparisonDiffAsync(comparison, comparison.Files.Single(f => f.Path == added));
        Check(Saw("added\n", ""), "external comparison uses an empty right side for deletion");
        await repo.ExternalComparisonDiffAsync(comparison, comparison.Files.Single(f => f.Path == peer));
        Check(Saw("", "incoming peer\n"), "external comparison uses an empty left side for addition");
        await repo.CheckoutAsync(branch);
        try { await repo.MergeAsync("incoming"); throw new Exception("expected conflict"); } catch (GitException) { }
        await repo.ExternalMergeAsync(file);
        var state = await repo.SnapshotAsync();
        Check(File.ReadAllText(disk) == "incoming\n" && state.Changes.Single(f => f.Path == file).Staged &&
            state.Changes.Single(f => f.Path == peer).Conflict, "external mergetool resolves only the chosen file");

        bool Saw(string a, string b) => File.ReadAllText(Path.Combine(recorder, "fg-left")) == a &&
            File.ReadAllText(Path.Combine(recorder, "fg-right")) == b;
        async Task Configure(string key, string value)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = repo.Root, UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "config", "--local", key, value }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new Exception("External tool fixture configuration failed.");
        }
    }

    private static async Task PartialAddDeleteAsync(GitRepository repo)
    {
        const string name = "部分 暂存.txt";
        var path = Path.Combine(repo.Root, name);
        await File.WriteAllTextAsync(path, "one\ntwo\nthree\n");
        await ToggleAsync(staged: false, "two");
        var staged = await repo.WorkingDiffAsync(name, true);
        Check(staged.Contains("+two\n") && !staged.Contains("+one\n"), "stage one line from untracked file");
        await repo.StageAsync([name]);
        await ToggleAsync(staged: true, "two");
        staged = await repo.WorkingDiffAsync(name, true);
        Check(staged.Contains("+one\n") && !staged.Contains("+two\n"), "unstage one line from newly added file");
        await repo.CommitAsync("partial file");
        File.Delete(path);
        await ToggleAsync(staged: false, "one");
        var working = await repo.WorkingDiffAsync(name, false);
        Check(working.Contains("-three\n") && !working.Contains("-one\n"), "stage partial deletion");
        await repo.StageAsync([name]);
        await ToggleAsync(staged: true, "three");
        staged = await repo.WorkingDiffAsync(name, true);
        Check(staged.Contains("-one\n") && !staged.Contains("-three\n") && !File.Exists(path), "restore selected deleted line to index only");

        async Task ToggleAsync(bool staged, string value)
        {
            var diff = ChangesDiff.Parse(await repo.WorkingDiffAsync(name, staged));
            var line = diff.Lines.Single(row => row.Text == value && row.Kind is DiffKind.Add or DiffKind.Delete);
            await repo.StagePatchAsync(diff.BuildPatch(line.Hunk, new HashSet<int> { line.Offset }, staged), staged);
        }
    }

    private static Task Put(GitRepository repo, string path, byte[] data) => File.WriteAllBytesAsync(Path.Combine(repo.Root, path), data);
    private static Task<byte[]> Read(GitRepository repo, string path) => File.ReadAllBytesAsync(Path.Combine(repo.Root, path));
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("Patch acceptance failed: " + label);
        Console.WriteLine("PASS " + label);
    }
}
