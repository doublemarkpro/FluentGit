using System.Globalization;

namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public string Root { get; }
    public bool IsBare { get; }
    private readonly string _gitDirectory;
    private readonly string _commonDirectory;
    private readonly bool _reftable;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private GitRepository(string root, string gitDirectory, bool bare = false)
    {
        Root = root;
        _gitDirectory = gitDirectory;
        var commonFile = Path.Combine(gitDirectory, "commondir");
        _commonDirectory = File.Exists(commonFile) ? Path.GetFullPath(File.ReadAllText(commonFile).Trim(), gitDirectory) : gitDirectory;
        _reftable = Directory.Exists(Path.Combine(_commonDirectory, "reftable"));
        IsBare = bare;
    }

    public RepositoryChangeMonitor WatchChanges() => new(Root, _gitDirectory, _commonDirectory);

    public static async Task<GitRepository> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetFullPath(path);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(L.Format($"目录不存在：{directory}"));
        var result = await GitProcess.RunAsync(directory,
            ["rev-parse", "--show-toplevel", "--absolute-git-dir"], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var probe = await GitProcess.RunAsync(directory, ["rev-parse", "--absolute-git-dir", "--is-bare-repository"], cancellationToken).ConfigureAwait(false);
            var bare = Lines(probe.Output);
            if (probe.ExitCode == 0 && bare is [var gitDirectory, "true"])
            {
                var root = Path.GetFullPath(gitDirectory);
                return new GitRepository(root, root, bare: true);
            }
        }
        var paths = Lines(result.EnsureSuccess());
        if (paths.Length != 2) throw new GitException(L.Text("此目录没有可用的 Git 工作区。"), -1);
        return new GitRepository(Path.GetFullPath(paths[0]), Path.GetFullPath(paths[1]));
    }

    public static async Task<GitRepository> InitAsync(string path, CancellationToken cancellationToken = default)
    {
        var directory = Directory.CreateDirectory(Path.GetFullPath(path));
        var result = await GitProcess.RunAsync(directory.FullName, ["init", "."], cancellationToken).ConfigureAwait(false);
        result.EnsureSuccess();
        return await OpenAsync(directory.FullName, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<GitRepository> CloneAsync(string url, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var destination = Path.GetFullPath(path);
        var result = await GitProcess.RunAsync(Environment.CurrentDirectory,
            ["clone", "--", url, destination], cancellationToken).ConfigureAwait(false);
        result.EnsureSuccess();
        return await OpenAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RepositorySnapshot> SnapshotAsync(CancellationToken cancellationToken = default)
    {
        var statusTask = StatusAsync(cancellationToken);
        var refsTask = GitProcess.RunAsync(Root, ["for-each-ref", "--sort=refname",
            "--format=%(refname)%00%(upstream:short)%00%(objectname)%00%(symref)%00%(upstream:track,nobracket)%00%(upstream:remotename)%00%(upstream:remoteref)",
            "refs/heads/", "refs/remotes/", "refs/tags/"], cancellationToken, environment: new Dictionary<string, string> { ["LC_ALL"] = "C" });
        var stashesTask = ReadStashLogAsync("%gd%x00%gs", cancellationToken);
        var remotesTask = ReadAsync(["remote"], cancellationToken);
        var operation = CurrentOperationAsync(cancellationToken);
        await Task.WhenAll(statusTask, refsTask, stashesTask, remotesTask, operation).ConfigureAwait(false);
        var status = statusTask.Result;
        var branches = new List<GitBranch>();
        var tags = new List<string>();
        foreach (var line in Lines(refsTask.Result.EnsureSuccess()))
        {
            var parts = line.Split('\0');
            var fullRef = parts[0];
            if (fullRef.StartsWith("refs/tags/", StringComparison.Ordinal))
                tags.Add(fullRef["refs/tags/".Length..]);
            else if (parts[3].Length == 0)
            {
                var remote = fullRef.StartsWith("refs/remotes/", StringComparison.Ordinal);
                var name = fullRef[(remote ? "refs/remotes/".Length : "refs/heads/".Length)..];
                var (ahead, behind) = TrackingCounts(parts[4]);
                branches.Add(new GitBranch(name, remote, !remote && !status.Detached && name == status.Branch, parts[1], parts[2])
                {
                    Ahead = ahead, Behind = behind, UpstreamGone = parts[4] == "gone", UpstreamRemote = parts[5],
                    UpstreamBranch = parts[6].StartsWith("refs/heads/", StringComparison.Ordinal) ? parts[6]["refs/heads/".Length..] : ""
                });
            }
        }
        var stashFields = Fields(stashesTask.Result);
        var stashes = new List<GitStash>();
        for (var i = 0; i < stashFields.Length; i += 2)
            stashes.Add(new(stashFields[i], stashFields[i + 1]));
        return new(status.Branch, status.Detached, status.HasHead, branches, tags,
            Lines(remotesTask.Result), stashes, status.Files, operation.Result)
        {
            RebaseEdit = File.Exists(Path.Combine(_gitDirectory, "rebase-merge", "amend"))
        };
    }

    public async Task<IReadOnlyList<GitCommit>> HistoryAsync(string? revision = null,
        int skip = 0, int take = 200, string? file = null, CancellationToken cancellationToken = default,
        bool directory = false, bool includeStashes = true, bool includeTags = true, bool includeReflog = false, bool firstParent = false,
        IReadOnlySet<string>? hiddenRefs = null, bool cachePage = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegative(take);
        var filtering = hiddenRefs is { Count: > 0 };
        Dictionary<string, string>? aliases = null;
        var args = new List<string> { "log", "--topo-order", filtering ? "--decorate=full" : "--decorate=short", "-z",
            "--format=%H%x00%P%x00%s%x00%an%x00%ae%x00%aI%x00%D%x00%b%x00%cn%x00%ce%x00%cI", $"--skip={skip}", $"--max-count={take}" };
        if (!includeTags) args.Add("--decorate-refs-exclude=refs/tags/*");
        if (firstParent) args.Add("--first-parent");
        if (file is not null && !directory) args.Add("--follow");
        var stashNames = new Dictionary<string, string>(StringComparer.Ordinal);
        string? input = null;
        if (revision is null)
        {
            var extraHeads = new HashSet<string>(StringComparer.Ordinal);
            if (filtering) (extraHeads, aliases) = await FilterGraphRootsAsync(hiddenRefs!, includeTags, includeReflog, cancellationToken).ConfigureAwait(false);
            else
            {
                args.Add("--exclude=refs/stash");
                if (!includeTags) args.Add("--exclude=refs/tags/*");
                args.Add("--all");
            }
            if (includeReflog && !filtering)
            {
                // Enumerate non-stash reflogs independently so hiding stashes also works with reflogs enabled.
                var logRefs = new List<string> { "log", "-g", "--format=%H", "--exclude=refs/stash" };
                if (!includeTags) logRefs.Add("--exclude=refs/tags/*");
                logRefs.Add("--all");
                extraHeads.UnionWith(Lines(await ReadAsync(logRefs, cancellationToken).ConfigureAwait(false)));
            }
            if (includeStashes)
            {
                var entries = Fields(await ReadStashLogAsync("%H%x00%gd", cancellationToken).ConfigureAwait(false));
                for (var i = 0; i < entries.Length; i += 2) stashNames.TryAdd(entries[i], entries[i + 1]);
                extraHeads.UnionWith(stashNames.Keys);
            }
            if (extraHeads.Count > 0)
            {
                args.Add("--stdin");
                input = string.Join('\n', extraHeads) + "\n";
            }
            else if (filtering) return [];
        }
        else
        {
            args.Add(RefArgument(revision));
            if (revision.StartsWith("stash@{", StringComparison.Ordinal))
                stashNames.TryAdd(await ResolveCommitAsync(revision, cancellationToken).ConfigureAwait(false), revision);
        }
        args.Add("--");
        if (file is not null) args.Add(file);
        string? cacheKey = null;
        if (cachePage && !includeReflog && !filtering && take <= 2048 &&
            (revision is null or "HEAD" || (revision.Length is 40 or 64 && revision.All(Uri.IsHexDigit))) &&
            await GraphSnapshotAsync(cancellationToken).ConfigureAwait(false) is { } snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cacheKey = snapshot + '\0' + string.Join('\0', args) + '\0' + input;
            if (HistoryPages.TryGet(cacheKey, out var cached)) return cached;
        }
        var output = await ReadAsync(args, cancellationToken, input).ConfigureAwait(false);
        var fields = Fields(output);
        var commits = new List<GitCommit>();
        for (var i = 0; i < fields.Length; i += 11)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var refs = filtering ? VisibleDecorations(fields[i + 6], hiddenRefs!, aliases) : fields[i + 6];
            if (stashNames.TryGetValue(fields[i], out var stash))
                refs = string.Join(", ", new[] { stash }.Concat(refs.Split(", ", StringSplitOptions.RemoveEmptyEntries).Where(r => r != "refs/stash")));
            commits.Add(new(fields[i], fields[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                fields[i + 2], fields[i + 3], fields[i + 4],
                DateTimeOffset.Parse(fields[i + 5], CultureInfo.InvariantCulture), refs, fields[i + 7].TrimEnd('\r', '\n'))
                { Committer = fields[i + 8], CommitterEmail = fields[i + 9], CommitterDate = DateTimeOffset.Parse(fields[i + 10], CultureInfo.InvariantCulture) });
        }
        if (cacheKey == null) return commits;
        var page = commits.AsReadOnly();
        HistoryPages.Store(cacheKey, page, 576L * commits.Count + 2L * output.Length);
        return page;
    }

    public async Task<IReadOnlyList<CommitFile>> CommitFilesAsync(string hash, CancellationToken cancellationToken = default)
    {
        var revisions = await DiffRevisionsAsync(hash, cancellationToken).ConfigureAwait(false);
        var args = new List<string> { "diff-tree", "--root", "--no-commit-id", "-r", "-z", "--find-renames", "--name-status" };
        args.AddRange(revisions);
        args.Add("--");
        return ParseNameStatus(await ReadAsync(args, cancellationToken).ConfigureAwait(false));
    }

    public async Task<string> CommitDiffAsync(string hash, string? path = null, CancellationToken cancellationToken = default)
    {
        var revisions = await DiffRevisionsAsync(hash, cancellationToken).ConfigureAwait(false);
        var args = new List<string> { "diff-tree", "--root", "--no-commit-id", "-r", "-p", "--no-color", "--no-ext-diff", "--find-renames" };
        args.AddRange(revisions);
        args.Add("--");
        if (path is not null)
        {
            var files = await CommitFilesAsync(hash, cancellationToken).ConfigureAwait(false);
            if (files.FirstOrDefault(f => f.Path == path)?.OriginalPath is { } oldPath) args.Add(oldPath);
            args.Add(path);
        }
        return await ReadPreviewAsync(args, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ReadPreviewAsync(IEnumerable<string> args, CancellationToken token, bool blame = false)
        => (await GitProcess.PreviewAsync(Root, args, token, blame: blame).ConfigureAwait(false)).Text;

    public async Task<string> WorkingDiffAsync(string path, bool staged, CancellationToken cancellationToken = default)
        => (await WorkingPreviewAsync(path, staged, cancellationToken).ConfigureAwait(false)).Text;

    public async Task<TextPreview> WorkingPreviewAsync(string path, bool staged, CancellationToken cancellationToken = default)
    {
        var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        var file = status.Files.FirstOrDefault(f => f.Path == path);
        if (!staged && file?.IndexStatus == '?')
        {
            return await GitProcess.PreviewAsync(Root, ["diff", "--no-index", "--no-ext-diff", "--no-textconv", "--no-color", "--src-prefix=a/", "--dst-prefix=b/", "--", "/dev/null", path],
                cancellationToken, noIndex: true).ConfigureAwait(false);
        }
        var args = new List<string> { "diff", "--no-ext-diff", "--no-textconv", "--no-color", "--src-prefix=a/", "--dst-prefix=b/", "--find-renames" };
        if (staged) args.Add("--cached");
        args.Add("--");
        if (file?.OriginalPath is { } oldPath) args.Add(oldPath);
        args.Add(path);
        return await GitProcess.PreviewAsync(Root, args, cancellationToken).ConfigureAwait(false);
    }

    public Task<string> BlameAsync(string path, string revision = "HEAD", CancellationToken cancellationToken = default)
        => ReadPreviewAsync(["blame", "--date=short", RefArgument(revision), "--", path], cancellationToken, blame: true);

    public async Task<IReadOnlyList<string>> FilesAtAsync(string revision, CancellationToken cancellationToken = default)
        => Fields(await ReadAsync(["ls-tree", "-r", "-z", "--name-only", RefArgument(revision)], cancellationToken).ConfigureAwait(false));

    public async Task<string> FileTextAsync(string revision, string path, CancellationToken cancellationToken = default,
        PreviewEncoding encoding = PreviewEncoding.Auto)
    {
        var blob = $"{RefArgument(revision)}:{path}";
        var size = await ReadAsync(["cat-file", "-s", blob], cancellationToken).ConfigureAwait(false);
        if (long.Parse(size.Trim(), CultureInfo.InvariantCulture) > 2 * 1024 * 1024) return L.Text("文件超过 2 MB，无法预览。");
        var content = await GitProcess.BlobAsync(Root, blob, cancellationToken).ConfigureAwait(false);
        return content.Contains((byte)0) ? L.Text("二进制文件") : SourceEncodingTools.FileText(content, encoding);
    }

    public async Task<byte[]?> ImageBytesAsync(string revision, string path, CancellationToken cancellationToken = default)
        => (await ReadImageObjectAsync($"{RefArgument(revision)}:{path}", cancellationToken).ConfigureAwait(false)).Bytes;

    public async Task<string> HeadMessageAsync(CancellationToken cancellationToken = default)
        => (await ReadAsync(["log", "-1", "--format=%B", "HEAD", "--"], cancellationToken).ConfigureAwait(false)).TrimEnd('\r', '\n');

    private async Task<string[]> DiffRevisionsAsync(string revision, CancellationToken token)
    {
        // A merge's changes are relative to its first parent. Shallow boundaries and root commits have no visible parent.
        var line = await ReadAsync(["rev-list", "--parents", "-n", "1", RefArgument(revision), "--"], token).ConfigureAwait(false);
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new GitException(L.Text("找不到指定的提交。"), -1);
        return parts.Length > 1 ? [parts[1], parts[0]] : [parts[0]];
    }

    private async Task<(string Branch, bool Detached, bool HasHead, IReadOnlyList<WorkingFile> Files)> StatusAsync(CancellationToken token)
    {
        if (IsBare) return await BareStatusAsync(token).ConfigureAwait(false);
        var records = Fields(await ReadAsync(["status", "--porcelain=v2", "--branch", "--renames", "-z", "--untracked-files=all"], token).ConfigureAwait(false));
        var branch = "";
        var oid = "";
        var files = new List<WorkingFile>();
        for (var i = 0; i < records.Length; i++)
        {
            var record = records[i];
            switch (record[0])
            {
                case '#':
                    if (record.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = record[14..];
                    if (record.StartsWith("# branch.oid ", StringComparison.Ordinal)) oid = record[13..];
                    break;
                case '?':
                    files.Add(new(record[2..], '?', '?', null));
                    break;
                case '1':
                case '2':
                case 'u':
                    var fields = record.Split(' ', record[0] switch { '1' => 9, '2' => 10, _ => 11 });
                    var xy = fields[1].Replace('.', ' ');
                    var oldPath = record[0] == '2' ? records[++i] : null;
                    files.Add(new(fields[^1], xy[0], xy[1], oldPath));
                    break;
            }
        }
        var detached = branch == "(detached)";
        return (detached ? oid[..Math.Min(8, oid.Length)] : branch, detached, oid.Length > 0 && oid != "(initial)", files);
    }

    private async Task<string?> CurrentOperationAsync(CancellationToken token)
    {
        if (Directory.Exists(Path.Combine(_gitDirectory, "rebase-merge")) ||
            Directory.Exists(Path.Combine(_gitDirectory, "rebase-apply"))) return "rebase";
        if (File.Exists(Path.Combine(_gitDirectory, "MERGE_HEAD"))) return "merge";
        if (File.Exists(Path.Combine(_gitDirectory, "CHERRY_PICK_HEAD"))) return "cherry-pick";
        if (File.Exists(Path.Combine(_gitDirectory, "REVERT_HEAD"))) return "revert";
        if (_reftable)
        {
            var heads = Lines(await ReadAsync(["cat-file", "--batch-check=%(objecttype)"], token,
                "MERGE_HEAD\nCHERRY_PICK_HEAD\nREVERT_HEAD\n").ConfigureAwait(false));
            for (int i = 0; i < heads.Length && i < 3; i++)
                if (heads[i] == "commit") return i switch { 0 => "merge", 1 => "cherry-pick", _ => "revert" };
        }
        return null;
    }

    private async Task<string> ReadAsync(IEnumerable<string> args, CancellationToken token, string? input = null, bool literalPathspecs = true)
        => (await GitProcess.RunAsync(Root, args, token, input, literalPathspecs: literalPathspecs).ConfigureAwait(false)).EnsureSuccess();

    private static string RefArgument(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.StartsWith('-') || value.Contains('\0')) throw new ArgumentException(L.Text("无效的 Git 引用名称。"));
        return value;
    }

    private static string[] Lines(string text) => text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    // A field, including an empty message body, may legitimately be empty. Strip only the final terminator.
    private static string[] Fields(string text) =>
        text.Length == 0 ? [] : (text.EndsWith('\0') ? text[..^1] : text).Split('\0');
}
