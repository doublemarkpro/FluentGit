using System.Diagnostics;
using FluentGit.Core;

internal static class InspectionAcceptance
{
    public static async Task RunAsync(string scratch, bool publicGitHub)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "inspection"));
        var root = repo.Root;
        Check(await repo.CreateIgnoreFileAsync(".NET / WinUI"), "initialize WinUI ignore template");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "app.dll"), "ignored");
        Check((await repo.IgnoredPathsAsync()).Contains("bin/"), "ignored directory is listed separately from changes");
        File.Delete(Path.Combine(root, "bin", "app.dll"));
        var ignore = Path.Combine(root, ".gitignore");
        await File.WriteAllTextAsync(ignore, "# user rules\n");
        Check(!await repo.CreateIgnoreFileAsync("Node.js") && await File.ReadAllTextAsync(ignore) == "# user rules\n",
            "initialization preserves existing ignore rules");
        Directory.CreateDirectory(Path.Combine(root, "目录"));
        await File.WriteAllBytesAsync(Path.Combine(root, "目录", "数据.bin"), [0, 0xff, 0x3, 42]);
        await File.WriteAllBytesAsync(Path.Combine(root, "空文件"), []);
        await repo.StageAsync([".gitignore", "目录/数据.bin", "空文件"]);
        await repo.CommitAsync("size fixture");
        var sizes = await repo.BlobSizesAsync();
        Check(sizes.Single(x => x.Path == "目录/数据.bin").Bytes == 4 && sizes.Single(x => x.Path == "空文件").Bytes == 0,
            "treemap obtains exact binary and zero-byte file sizes");
        GitDiagnostics.Enabled = true;
        Check((await repo.BenchmarkAsync()).Count(x => x.Elapsed > TimeSpan.Zero) == 3, "three read-only benchmark measurements");
        Check(GitDiagnostics.Snapshot().Count(i => i.Directory == root && i.ExitCode == 0) == 3, "Git command log includes time and exit codes");
        GitDiagnostics.Enabled = false;
        await repo.AnnotateTagAsync("v1", "正式版本");
        Check((await Git(root, "cat-file", "-t", "refs/tags/v1")).Trim() == "tag"
            && (await Git(root, "tag", "-l", "--format=%(contents:subject)", "v1")).Trim() == "正式版本", "annotated tag message");

        string identityPath = Path.Combine(scratch, "test ' key");
        await File.WriteAllTextAsync(identityPath, "fixture");
        await repo.SetSshIdentityAsync(identityPath);
        Check(await repo.SshCommandAsync() == "ssh -o IdentitiesOnly=yes -i '" + identityPath.Replace('\\', '/').Replace("'", "'\"'\"'") + "'",
            "repository SSH setting quotes whitespace and apostrophes");
        await repo.SetSshIdentityAsync(null);
        Check(await repo.SshCommandAsync() == "", "restore inherited SSH configuration");
        await repo.SetSigningKeyAsync("fixture-key");
        Check(await repo.SigningKeyAsync() == "fixture-key", "repository signing key");
        var source = (await Git(root, "rev-parse", "HEAD")).Trim();
        Check(!await repo.HasCommitConflictsAsync(source, true), "preview revert of root without changing HEAD or index");
        await Git(root, "update-ref", "refs/pull/12/head", source);
        var consumer = await GitRepository.InitAsync(Path.Combine(scratch, "pull request"));
        const string address = "https://github.com/example/fixture.git";
        await consumer.AddRemoteAsync("review", address);
        await Git(consumer.Root, "config", "url." + root.Replace('\\', '/') + ".insteadOf", address);
        var pr = new PullRequestInfo(12, "Review", "tester", "main", "topic", "Example/Fixture");
        await consumer.FetchPullRequestAsync("review", pr, "topic");
        Check((await Git(consumer.Root, "rev-parse", "refs/heads/topic")).Trim() == source
            && string.IsNullOrWhiteSpace(await Git(consumer.Root, "for-each-ref", "refs/fluentgit/")), "fetch GitHub PR head to a new branch through a rewritten remote");
        try { await consumer.FetchPullRequestAsync("review", pr, "topic"); throw new Exception("Existing branch accepted"); }
        catch (InvalidOperationException) { Check((await Git(consumer.Root, "rev-parse", "topic")).Trim() == source, "PR fetch preserves existing branch"); }
        await Git(root, "branch", "review-point", "HEAD");
        await Git(root, "worktree", "add", "-b", "in-use", Path.Combine(scratch, "review-linked"), "HEAD");
        await repo.InteractiveRebaseAsync("main", source, [new(source, RebaseAction.Reword, "reviewed size fixture")], updateRefs: true);
        var updated = (await Git(root, "rev-parse", "HEAD")).Trim();
        Check(updated != source && (await Git(root, "rev-parse", "review-point")).Trim() == updated
            && (await Git(root, "rev-parse", "in-use")).Trim() == source, "interactive rebase update-refs respects checked-out worktrees");
        await File.WriteAllTextAsync(ignore, "# independently changed\n");
        await repo.StageAsync([".gitignore"]); await repo.CommitAsync("overlapping edit");
        var beforePreview = await repo.ResolveCommitAsync("HEAD");
        Check(await repo.HasCommitConflictsAsync(source, true) && await repo.ResolveCommitAsync("HEAD") == beforePreview
            && (await repo.SnapshotAsync()).Changes.Count == 0, "revert preview reports conflict without touching worktree");
        var refDir = Directory.CreateDirectory(Path.Combine(scratch, "reftable")).FullName;
        await Git(refDir, "init", "--ref-format=reftable", ".");
        var table = await GitRepository.OpenAsync(refDir);
        string conflictFile = Path.Combine(refDir, "test.txt");
        async Task Commit(string content)
        {
            await File.WriteAllTextAsync(conflictFile, content); await table.StageAsync(["test.txt"]); await table.CommitAsync(content);
        }
        await Commit("base"); await Git(refDir, "switch", "-c", "side"); await Commit("side");
        await Git(refDir, "switch", "main"); await Commit("main");
        Check(await table.HasCommitConflictsAsync("side", false), "cherry-pick preflight detects divergent edits");
        try { await table.CherryPickAsync("side"); throw new Exception("Expected conflict"); } catch (GitException) { }
        Check((await table.SnapshotAsync()).Operation == "cherry-pick", "detect cherry-pick state with reftable backend");
        await table.AbortAsync();
        Check((await table.SnapshotAsync()).Operation is null && await File.ReadAllTextAsync(conflictFile) == "main", "abort reftable cherry-pick");
        if (!publicGitHub) return;

        // Exercise the anonymous API path independently of the user's CLI login and key store.
        var names = new[] { "GH_CONFIG_DIR", "GH_TOKEN", "GITHUB_TOKEN" };
        var old = names.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            Environment.SetEnvironmentVariable(names[0], Directory.CreateDirectory(Path.Combine(scratch, "empty-gh")).FullName);
            Environment.SetEnvironmentVariable(names[1], null); Environment.SetEnvironmentVariable(names[2], null);
            await repo.AddRemoteAsync("public-test", "https://github.com/microsoft/WindowsAppSDK.git");
            var items = await repo.PullRequestsAsync("public-test");
            Check(items.Count > 0 && items.All(p => p.Number > 0 && p.Base.Length > 0 && p.Head.Length > 0),
                $"anonymous public GitHub pull requests ({items.Count} open)");
        }
        finally { for (var i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], old[i]); }
    }

    private static async Task<string> Git(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!;
        var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new Exception(await stderr);
        return await stdout;
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
}
