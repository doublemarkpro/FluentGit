namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public string WorkingEditorPath(string path) => RegularWorkTreeFile(path, allowMissing: false);

    public async Task ExternalWorkingDiffAsync(WorkingFile file, bool staged, string? tool = null, CancellationToken cancellationToken = default)
    {
        var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        if (!status.Files.Contains(file) || file.Conflict || !(staged ? file.Staged : file.Unstaged))
            throw new InvalidOperationException(L.Text("文件状态已经改变。请重新选择要对比的文件。"));
        var selected = await ToolNameAsync(tool, false, cancellationToken).ConfigureAwait(false);
        var args = new List<string> { "difftool", "--no-prompt", "--trust-exit-code", $"--tool={selected}" };
        var untracked = file.IndexStatus == '?';
        if (untracked) args.Add("--no-index");
        if (staged) args.Add("--cached");
        args.Add("--");
        if (untracked) args.Add("/dev/null");
        else if ((staged ? file.IndexStatus : file.WorkTreeStatus) is 'R' or 'C' && file.OriginalPath is { } original)
            args.Add(original);
        args.Add(file.Path);
        var result = await GitProcess.RunAsync(Root, args, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 && !(untracked && result.ExitCode == 1)) result.EnsureSuccess();
    }

    public async Task ExternalRevisionDiffAsync(string revision, CommitFile file, string? tool = null, CancellationToken cancellationToken = default)
    {
        var commits = await DiffRevisionsAsync(revision, cancellationToken).ConfigureAwait(false);
        var before = commits.Length > 1 ? commits[0] :
            (await ReadAsync(["hash-object", "-t", "tree", "--stdin"], cancellationToken, "").ConfigureAwait(false)).Trim();
        await RunRevisionPairToolAsync(before, commits[^1], file, tool, cancellationToken).ConfigureAwait(false);
    }

    public Task ExternalComparisonDiffAsync(GitComparison comparison, CommitFile file, string? tool = null, CancellationToken cancellationToken = default)
        => RunRevisionPairToolAsync(comparison.LeftHash, comparison.RightHash, file, tool, cancellationToken);

    private async Task RunRevisionPairToolAsync(string before, string after, CommitFile file, string? tool, CancellationToken cancellationToken)
    {
        var selected = await ToolNameAsync(tool, false, cancellationToken).ConfigureAwait(false);
        var args = new List<string> { "difftool", "--no-prompt", "--trust-exit-code", $"--tool={selected}",
            "--find-renames", RefArgument(before), RefArgument(after), "--" };
        if (file.OriginalPath is { } original) args.Add(original);
        args.Add(file.Path);
        await ReadAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public Task ExternalMergeAsync(string path, string? tool = null, CancellationToken cancellationToken = default)
        => WriteAsync(async () =>
        {
            var files = (await StatusAsync(cancellationToken).ConfigureAwait(false)).Files;
            if (!files.Any(f => f.Path == path && f.Conflict)) throw new InvalidOperationException(L.Text("此文件已无待解决的冲突。"));
            var selected = await ToolNameAsync(tool, true, cancellationToken).ConfigureAwait(false);
            await ReadAsync(["mergetool", "--no-prompt", $"--tool={selected}", "--", path], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public static void ValidateToolName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!char.IsAsciiLetterOrDigit(name[0]) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '+')))
            throw new ArgumentException(L.Text("请输入 Git 工具名称，例如 meld 或 kdiff3。"));
    }

    private async Task<string> ToolNameAsync(string? name, bool merge, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            var keys = merge ? new[] { "merge.tool" } : new[] { "diff.tool", "merge.tool" };
            foreach (var key in keys)
            {
                var configured = await ConfigAsync(key, token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(configured)) { name = configured.Trim(); break; }
            }
        }
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(L.Format($"请在 FluentGit 的外部工具设置中选择工具，或设置 Git 的 {(merge ? "merge.tool" : "diff.tool")}。"));
        ValidateToolName(name);
        return name;
    }

    public async Task<string> MaterializeRevisionFileAsync(string revision, string path, string cacheDirectory,
        CancellationToken cancellationToken = default)
    {
        var entry = Fields(await ReadAsync(["ls-tree", "-z", RefArgument(revision), "--", path], cancellationToken).ConfigureAwait(false));
        if (entry.Length != 1) throw new InvalidOperationException(L.Text("此版本没有此文件。"));
        var tab = entry[0].IndexOf('\t');
        var meta = entry[0][..tab].Split(' ');
        if (meta[1] != "blob" || entry[0][(tab + 1)..] != path) throw new InvalidOperationException(L.Text("请选择一个文件。"));
        var directory = Directory.CreateDirectory(Path.Combine(cacheDirectory, meta[2])).FullName;
        var original = Path.GetFileName(path);
        var name = new string(original.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
        var destination = Path.Combine(directory, "revision-" + name);
        if (File.Exists(destination)) return destination;
        var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await GitProcess.CopyBlobAsync(Root, meta[2], temp, cancellationToken).ConfigureAwait(false);
            try { File.Move(temp, destination); }
            catch (IOException) when (File.Exists(destination)) { /* Another view opened the same blob. */ }
            File.SetAttributes(destination, File.GetAttributes(destination) | FileAttributes.ReadOnly);
            return destination;
        }
        finally { File.Delete(temp); }
    }
}
