using FluentGit.Core;
using System.Diagnostics;
using System.Text;

internal static partial class Program
{
    private static async Task VersionSearchAsync(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "版本检索"));
        // Exceed both the UI page size and the search batch in a single Git invocation.
        var start = new ProcessStartInfo("git", "fast-import --quiet")
        {
            WorkingDirectory = repo.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        using (var import = Process.Start(start)!)
        {
            var buffer = new StringBuilder();
            for (var i = 0; i < 265; i++)
            {
                var actor = i == 0 ? "林工 <lin@example.invalid>" : "Ming <ming@example.invalid>";
                var note = i == 0 ? "首版 [R1].*\n\n校准方式" : i % 2 == 0 ? $"Milestone {i}" : $"Build {i}";
                var file = i == 0 ? "固件/Old [driver].c" : "src/update.c";
                buffer.Append($"commit refs/heads/main\ncommitter {actor} {1720000000 + i} +0800\n");
                buffer.Append($"data {Encoding.UTF8.GetByteCount(note)}\n{note}\nM 100644 inline {file}\n");
                buffer.Append($"data {i.ToString().Length}\n{i}\n\n");
            }
            await import.StandardInput.WriteAsync(buffer.ToString());
            import.StandardInput.Close();
            await import.WaitForExitAsync();
            if (import.ExitCode != 0) throw new Exception("git fast-import failed");
        }
        await CliAsync(repo.Root, "restore", "--source=HEAD", "--staged", "--worktree", "--", ".");
        var first = await repo.SearchVersionsAsync("HEAD", "  [r1].*  ");
        string root = first.Versions.Single().Hash;
        Check(first.NextOffset == null && root == await repo.ResolveCommitAsync("HEAD~264"),
            "simple version search finds a literal subject beyond the first search batch");
        foreach (var term in new[] { "林工", "LIN@EXAMPLE", "校准方式", root[..11].ToUpperInvariant(), @"固件\OLD [driver].C" })
        {
            var match = await repo.SearchVersionsAsync(first.Head, term);
            Check(match.Versions.Single().Hash == root, $"simple version search matches {term}");
        }

        var page = await repo.SearchVersionsAsync("HEAD", "milestone", take: 60);
        Check(page.Versions.Count == 60 && page.NextOffset == 120, "simple history cursor counts unfiltered commits");
        await CliAsync(repo.Root, "mv", "固件/Old [driver].c", "固件/新模块.c");
        await repo.CommitAsync("Milestone changed after search");
        var next = await repo.SearchVersionsAsync(page.Head, "milestone", page.NextOffset!.Value, take: 60);
        var last = await repo.SearchVersionsAsync(page.Head, "milestone", next.NextOffset!.Value, take: 12);
        var all = page.Versions.Concat(next.Versions).Concat(last.Versions).Select(v => v.Subject);
        Check(last.NextOffset == null && all.SequenceEqual(Enumerable.Range(1, 132).Reverse().Select(i => $"Milestone {2 * i}")),
            "simple paging pins the history, skips no matches, and ends on an exact page boundary");

        var renamed = await repo.SearchVersionsAsync("HEAD", "old [driver]");
        var latest = await repo.ResolveCommitAsync("HEAD");
        Check(renamed.Versions.Select(v => v.Hash).SequenceEqual([latest, root]) &&
              (await repo.SearchVersionsAsync("HEAD", "新模块.c")).Versions.Single().Hash == latest,
            "simple search recognizes both paths of a rename");
        var empty = await repo.SearchVersionsAsync("HEAD", "--all");
        var reset = await repo.SearchVersionsAsync("HEAD", "   ");
        Check(empty.Versions.Count == 0 && empty.NextOffset == null && reset.NextOffset == 60 &&
              reset.Versions.Count == 60 && reset.Versions[0].Hash == latest,
            "an unmatched literal query and a cleared filter have distinct results");
        await ExpectAsync<OperationCanceledException>(() => repo.SearchVersionsAsync("HEAD", "old", token: new(true)));
        await ExpectAsync<ArgumentOutOfRangeException>(() => repo.SearchVersionsAsync("HEAD", "", take: 0));
        Check((await repo.SnapshotAsync()).Changes.Count == 0 && latest == await repo.ResolveCommitAsync("HEAD"),
            "simple version queries can be cancelled and leave the worktree and history intact");
    }
}
