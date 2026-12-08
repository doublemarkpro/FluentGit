namespace FluentGit.Core;

public sealed record GitPatchCheck(bool CanApply, string Summary, string Diagnostic);

public sealed partial class GitRepository
{
    public async Task<byte[]> ExportWorkingPatchAsync(IEnumerable<WorkingFile> files, bool staged, CancellationToken cancellationToken = default)
    {
        var selected = files.DistinctBy(f => f.Path).ToArray();
        if (selected.Length == 0) throw new ArgumentException(L.Text("请选择要导出的文件。"));
        var current = (await StatusAsync(cancellationToken).ConfigureAwait(false)).Files.ToHashSet();
        if (selected.Any(f => !current.Contains(f) || f.Conflict || !(staged ? f.Staged : f.Unstaged)))
            throw new InvalidOperationException(L.Text("所选文件的状态已改变或仍有冲突。请刷新后重试。"));

        using var patch = new MemoryStream();
        // Keep rename pairs in the same invocation and stay below the Windows
        // command-line limit even for selections containing thousands of paths.
        var paths = new List<string>();
        var length = 0;
        foreach (var file in selected.Where(f => f.IndexStatus != '?'))
        {
            var pair = file.OriginalPath is { } old && (staged ? file.IndexStatus : file.WorkTreeStatus) is 'R' or 'C'
                ? new[] { old, file.Path } : [file.Path];
            var size = pair.Sum(p => p.Length + 5);
            if (paths.Count > 0 && length + size > 22000) await FlushAsync().ConfigureAwait(false);
            paths.AddRange(pair);
            length += size;
        }
        await FlushAsync().ConfigureAwait(false);
        foreach (var file in selected.Where(f => f.IndexStatus == '?'))
        {
            var diff = await PatchOutputAsync(["diff", "--no-index"], ["--", "/dev/null", file.Path],
                cancellationToken, noIndex: true).ConfigureAwait(false);
            patch.Write(diff);
        }
        return patch.ToArray();

        async Task FlushAsync()
        {
            if (paths.Count == 0) return;
            string[] args = staged ? ["diff", "--cached"] : ["diff"];
            var diff = await PatchOutputAsync(args, ["--", .. paths], cancellationToken).ConfigureAwait(false);
            patch.Write(diff);
            paths.Clear();
            length = 0;
        }
    }

    public async Task<byte[]> ExportCommitPatchAsync(string revision, CancellationToken cancellationToken = default)
    {
        var commits = await DiffRevisionsAsync(revision, cancellationToken).ConfigureAwait(false);
        return await PatchOutputAsync(["diff-tree", "--root", "--no-commit-id", "-r"], [.. commits, "--"], cancellationToken).ConfigureAwait(false);
    }

    public Task<byte[]> ExportRangePatchAsync(string fromExclusive, string toInclusive, CancellationToken cancellationToken = default)
        => PatchOutputAsync(["diff"], [RefArgument(fromExclusive), RefArgument(toInclusive), "--"], cancellationToken);

    public Task<byte[]> ExportStashPatchAsync(string stash, CancellationToken cancellationToken = default)
        => PatchOutputAsync(["stash", "show", "--include-untracked"], [RefArgument(stash)], cancellationToken);

    private async Task<byte[]> PatchOutputAsync(string[] command, string[] target, CancellationToken token, bool noIndex = false)
    {
        var temp = Path.GetTempFileName();
        try
        {
            // Git writes raw diff bytes. Passing stdout through a text decoder would
            // silently alter non-UTF-8 text, even with --binary enabled.
            var result = await GitProcess.RunAsync(Root,
                ["-c", "diff.noprefix=false", "-c", "diff.mnemonicPrefix=false",
                    "-c", "diff.srcPrefix=a/", "-c", "diff.dstPrefix=b/", .. command,
                    "-p", "--no-color", "--no-ext-diff", "--no-textconv", "--binary", "--full-index",
                    $"--output={temp}", .. target], token).ConfigureAwait(false);
            if (result.ExitCode != 0 && !(noIndex && result.ExitCode == 1)) result.EnsureSuccess();
            return await File.ReadAllBytesAsync(temp, token).ConfigureAwait(false);
        }
        finally { File.Delete(temp); }
    }

    public async Task<GitPatchCheck> CheckPatchAsync(byte[] patch, bool stage = false, CancellationToken cancellationToken = default)
    {
        var temp = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(temp, patch, cancellationToken).ConfigureAwait(false);
            var summary = await GitProcess.RunAsync(Root, ["apply", "--stat", "--summary", "--", temp], cancellationToken).ConfigureAwait(false);
            if (summary.ExitCode != 0) return new(false, "", summary.Error.Trim());
            var check = await GitProcess.RunAsync(Root, ApplyArguments(temp, stage, true), cancellationToken).ConfigureAwait(false);
            return new(check.ExitCode == 0, summary.Output.TrimEnd(), check.Error.Trim());
        }
        finally { File.Delete(temp); }
    }

    public Task ApplyPatchAsync(byte[] patch, bool stage = false, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var temp = Path.GetTempFileName();
            try
            {
                await File.WriteAllBytesAsync(temp, patch, cancellationToken).ConfigureAwait(false);
                await ReadAsync(ApplyArguments(temp, stage, true), cancellationToken).ConfigureAwait(false);
                await ReadAsync(ApplyArguments(temp, stage, false), cancellationToken).ConfigureAwait(false);
            }
            finally { File.Delete(temp); }
        }, cancellationToken);

    private static List<string> ApplyArguments(string path, bool stage, bool check)
    {
        var args = new List<string> { "apply", "--whitespace=nowarn" };
        if (check) args.Add("--check");
        if (stage) args.Add("--index");
        args.Add("--");
        args.Add(path);
        return args;
    }
}
