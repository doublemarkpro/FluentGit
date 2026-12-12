using FluentGit.Core;

internal static partial class Program
{
    private static async Task SimpleModeAsync(string scratch)
    {
        var dir = Path.Combine(scratch, "simple 代码");
        var repo = await GitRepository.InitAsync(dir);
        void Write(string path, string text = "sample\n")
        {
            var file = Path.Combine(dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        Write("Project.ewp");
        Write("Src/sample [1].c");
        Write("Src/sample 1.c");
        Write("notes.txt");
        Write("Debug/Obj/sample.o");
        Write("Debug/firmware.hex");
        Write(".env.local");
        Write("Src/options.c", "const char *password = \"example\";");
        var snap = await repo.SnapshotAsync();
        var project = await repo.DetectProjectAsync(snap);
        Check(project.Types.Contains("IAR") && project.Classify("Src/sample [1].c") == SimpleFileKind.Project &&
            project.Classify("Debug/Obj/sample.o") == SimpleFileKind.Output &&
            project.Classify("Debug/firmware.hex") == SimpleFileKind.Firmware, "simple mode detects projects and distinguishes firmware");
        var mixed = SimpleProject.Detect(["example.uvprojx", "device.ioc", "src/app.csproj", "tools/requirements.txt", "app/package.json", "CMakeLists.txt"]);
        Check(mixed.Types.Count == 6 && mixed.Classify("src/obj/x.cs") == SimpleFileKind.Output &&
            mixed.Classify("dist/out.js") == SimpleFileKind.Output, "mixed nested projects and generated files");
        Check((await repo.SimpleWarningsAsync([".env.local", "Src/options.c", "Src/sample 1.c"], project)).Count == 2,
            "simple mode credential warnings");
        await repo.StageAsync(["notes.txt"]);
        snap = await repo.SnapshotAsync();
        await repo.SaveVersionAsync(snap, ["Project.ewp", "Src/sample [1].c"], "First version");
        Check((await repo.FilesAtAsync("HEAD")).Order().SequenceEqual(new[] { "Project.ewp", "Src/sample [1].c" }.Order()) &&
            (await repo.SnapshotAsync()).Changes.Single(c => c.Staged).Path == "notes.txt", "first version honors literal selection and leaves other files staged");
        Write("notes.txt", "unstaged too\n");
        Write("Src/sample [1].c", "two\n");
        snap = await repo.SnapshotAsync();
        await ExpectAsync<InvalidOperationException>(() => repo.SaveVersionAsync(snap, ["notes.txt"], "must fail"));
        await repo.SaveVersionAsync(snap, ["Src/sample [1].c"], "Only selected");
        Check((await repo.WorkingDiffAsync("notes.txt", true)).Contains("+sample") &&
            (await repo.WorkingDiffAsync("notes.txt", false)).Contains("+unstaged too"), "unrelated partial staging is preserved");
        await ExpectAsync<InvalidOperationException>(() => repo.SaveVersionAsync(snap, ["Src/sample 1.c"], "stale"));
        await CliAsync(dir, "mv", "Project.ewp", "Renamed.ewp");
        Write("Project.ewp", "a different, unselected project\n");
        snap = await repo.SnapshotAsync();
        await ExpectAsync<InvalidOperationException>(() => repo.SaveVersionAsync(snap, ["Renamed.ewp"], "Ambiguous rename"));
        Check(!repo.SimpleSelectable(snap.Changes.Single(f => f.Path == "Renamed.ewp")),
            "rename cannot include a replacement at the old path");
        File.Delete(Path.Combine(dir, "Project.ewp"));
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), ["Renamed.ewp"], "Rename");
        Check((await repo.FilesAtAsync("HEAD")).Contains("Renamed.ewp") && !(await repo.FilesAtAsync("HEAD")).Contains("Project.ewp"),
            "simple version includes both sides of rename");
        File.Delete(Path.Combine(dir, "Src/sample [1].c"));
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), ["Src/sample [1].c"], "Delete");
        Check(!(await repo.FilesAtAsync("HEAD")).Contains("Src/sample [1].c"), "simple version records a selected deletion");

        Write(".git/info/exclude", "# existing\r\n/untouched.log\r\n");
        await repo.IgnoreLocalAsync(["Debug/Obj/sample.o"], true);
        Write("Debug/Obj/other.o");
        Write("Debug/other.o");
        var rule = repo.LocalIgnoreRules().Single();
        snap = await repo.SnapshotAsync();
        Check(rule == "/Debug/Obj/*.o" && !snap.Changes.Any(c => c.Path.StartsWith("Debug/Obj/")) &&
            snap.Changes.Any(c => c.Path == "Debug/other.o") && File.Exists(Path.Combine(dir, "Debug/Obj/sample.o")),
            "local ignore applies to the chosen folder and keeps files");
        await ExpectAsync<InvalidOperationException>(() => repo.IgnoreLocalAsync(["notes.txt"], false));
        await repo.RestoreLocalRuleAsync(rule);
        Write("Debug/[a] b.o");
        await repo.IgnoreLocalAsync(["Debug/[a] b.o"], false);
        Check(!(await repo.SnapshotAsync()).Changes.Any(c => c.Path == "Debug/[a] b.o"), "special characters in ignore rules are literal");
        await repo.RestoreLocalRuleAsync(repo.LocalIgnoreRules().Single());
        Check(File.ReadAllText(Path.Combine(dir, ".git/info/exclude")) == "# existing\r\n/untouched.log\r\n" &&
            (await repo.SnapshotAsync()).Changes.Any(c => c.Path == "Debug/Obj/sample.o"), "removing managed rules preserves custom excludes");
        Write("hooks/pre-commit", "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(dir, "hooks/pre-commit"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        await CliAsync(dir, "config", "core.hooksPath", "hooks");
        snap = await repo.SnapshotAsync();
        var index = Path.Combine(dir, ".git/index");
        var bytes = File.ReadAllBytes(index);
        await ExpectAsync<GitException>(() => repo.SaveVersionAsync(snap, ["Src/sample 1.c"], "Rejected"));
        Check(File.ReadAllBytes(index).SequenceEqual(bytes) && !File.Exists(index + ".lock"), "rejected commit leaves the original index intact");
        await CliAsync(dir, "config", "--unset", "core.hooksPath");

        var remote = Path.Combine(scratch, "simple-upstream.git");
        await CliAsync(scratch, "init", "--bare", remote);
        await repo.AddRemoteAsync("origin", remote);
        var first = await repo.ReviewUploadAsync(await repo.SnapshotAsync(), "origin");
        Check(first.Commits.Count == 4 && first.Destination == "main", "first upload discloses all four pending versions");
        await repo.UploadVersionsAsync(first);
        snap = await repo.SnapshotAsync();
        Check(snap.Branches.Single(b => b.Current).UpstreamRemote == "origin" &&
            (await repo.ReviewUploadAsync(snap, "origin")).Commits.Count == 0, "upload sets upstream and matches remote");
        Write("a.c");
        await ExpectAsync<InvalidOperationException>(() => repo.SaveVersionAsync(snap, ["a.c"], "Unreviewed file"));
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), ["a.c"], "New version");
        var stale = await repo.ReviewUploadAsync(await repo.SnapshotAsync(), "origin");
        Write("b.c");
        await repo.SaveVersionAsync(await repo.SnapshotAsync(), ["b.c"], "Second version");
        await ExpectAsync<InvalidOperationException>(() => repo.UploadVersionsAsync(stale));
        var review = await repo.ReviewUploadAsync(await repo.SnapshotAsync(), "origin");
        Check(review.Commits.Count == 2, "stale upload review cannot send additional versions");
        var offline = await repo.LocalVersionsAsync(await repo.SnapshotAsync(), "origin");
        Check(offline != null && offline.SetEquals(review.Commits.Select(c => c.Hash)),
            "offline version history matches the remote review for an up-to-date tracking ref");
        await CliAsync(dir, "config", "remote.origin.mirror", "true");
        await ExpectAsync<InvalidOperationException>(() => repo.UploadVersionsAsync(review));
        await CliAsync(dir, "config", "--unset", "remote.origin.mirror");
        Check((await repo.ReviewUploadAsync(await repo.SnapshotAsync(), "origin")).Commits.Count == 2,
            "mirror configuration cannot send unreviewed branches");
        var peer = await GitRepository.CloneAsync(remote, Path.Combine(scratch, "simple-peer"));
        await CommitFileAsync(peer, "peer.txt", "from peer");
        await peer.PushBranchAsync("main", "origin", "main");
        await ExpectAsync<InvalidOperationException>(() => repo.UploadVersionsAsync(review));
        await ExpectAsync<InvalidOperationException>(async () => await repo.ReviewUploadAsync(await repo.SnapshotAsync(), "origin"));
        Check(await repo.ResolveCommitAsync("HEAD") == review.Commits[0].Hash, "remote update blocks upload without losing the local version");
    }
}
