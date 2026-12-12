namespace FluentGit.Core;

public enum SimpleGroup { Source, Header, Configuration, Documentation, Build, Other }

public sealed record SimpleSaveFile(WorkingFile File, SimpleGroup Group, long Bytes, string? Warning)
{
    internal string? Fingerprint { get; init; }
}

public sealed class SimpleSaveReview
{
    internal SimpleSaveReview(GitRepository repository, RepositorySnapshot state, List<SimpleSaveFile> files) =>
        (Repository, State, Files) = (repository, state, files.AsReadOnly());

    internal GitRepository Repository { get; }
    internal RepositorySnapshot State { get; }
    public IReadOnlyList<SimpleSaveFile> Files { get; }
    public int Skipped => State.Changes.Count - Files.Count;
}

public sealed record SimpleIgnoreReason(string Path, bool Tracked, string? Source, int Line, string? Pattern)
{
    public bool Ignored => !Tracked && Pattern != null && !Pattern.StartsWith('!');
}

public sealed partial class GitRepository
{
    public static SimpleGroup FileGroup(string path, SimpleFileKind kind)
    {
        if (kind is SimpleFileKind.Output or SimpleFileKind.Firmware) return SimpleGroup.Build;
        if (kind == SimpleFileKind.Sensitive) return SimpleGroup.Other;
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (name is "readme" or "license" or "changelog") return SimpleGroup.Documentation;
        if (name is "cmakelists.txt" or "requirements.txt") return SimpleGroup.Configuration;
        return Path.GetExtension(name) switch
        {
            ".h" or ".hh" or ".hpp" or ".hxx" or ".inc" or ".inl" => SimpleGroup.Header,
            ".c" or ".cc" or ".cpp" or ".cxx" or ".s" or ".asm" or ".cla" or ".rs" or ".go" or ".cs" or
            ".fs" or ".vb" or ".py" or ".pyw" or ".js" or ".ts" or ".jsx" or ".tsx" or ".java" or ".kt" or
            ".html" or ".css" or ".xaml" or ".vue" or ".sh" or ".ps1" => SimpleGroup.Source,
            ".md" or ".txt" or ".rst" or ".pdf" or ".doc" or ".docx" or ".adoc" => SimpleGroup.Documentation,
            ".json" or ".xml" or ".yml" or ".yaml" or ".toml" or ".ini" or ".config" or ".cfg" or
            ".gitignore" or ".gitattributes" or ".editorconfig" or ".gitmodules" => SimpleGroup.Configuration,
            _ => kind == SimpleFileKind.Project ? SimpleGroup.Configuration : SimpleGroup.Other
        };
    }

    public async Task<SimpleSaveReview> ReviewSimpleSaveAsync(RepositorySnapshot state, IEnumerable<string> paths,
        SimpleProject project, CancellationToken token = default)
    {
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0) throw new ArgumentException(L.Text("请先勾选文件。"));
        var files = new List<SimpleSaveFile>();
        byte[] sample = new byte[64 * 1024];
        foreach (var file in state.Changes.Where(f => selected.Contains(f.Path)))
        {
            token.ThrowIfCancellationRequested();
            if (!SimpleSelectable(file)) throw SelectionChanged();
            string path = RegularWorkTreeFile(file.Path, true);
            var kind = project.Classify(file.Path);
            string? hash = null;
            long size = 0;
            string? warning = null;
            if (file.IndexStatus == 'D' || file.WorkTreeStatus == 'D')
            {
                if (Path.Exists(path)) throw SelectionChanged();
                warning = L.Text("已删除");
            }
            else
            {
                await using var input = OpenDiscardFile(path);
                size = input.Length;
                int n = await input.ReadAtLeastAsync(sample, sample.Length, false, token).ConfigureAwait(false);
                input.Position = 0;
                hash = await FingerprintAsync(input, token).ConfigureAwait(false);
                warning = kind == SimpleFileKind.Sensitive || ContainsCredential(sample.AsSpan(0, n))
                    ? L.Text("可能含密钥")
                    : kind == SimpleFileKind.Output ? L.Text("编译产物")
                    : kind == SimpleFileKind.Firmware ? L.Text("固件")
                    : size >= 10 * 1024 * 1024 ? L.Text("大文件") : null;
            }
            files.Add(new(file, FileGroup(file.Path, kind), size, warning) { Fingerprint = hash });
        }
        if (files.Count != selected.Count || files.Select(f => f.File.Path).Distinct().Count() != selected.Count)
            throw SelectionChanged();
        return new(this, state, files);
    }

    private static InvalidOperationException SelectionChanged() =>
        new(L.Text("所选文件已变化或包含部分暂存的改动，请刷新或切换到专业模式。"));

    private async Task VerifySelectionAsync(SimpleSaveReview review, CancellationToken token)
    {
        foreach (var item in review.Files)
        {
            string path = RegularWorkTreeFile(item.File.Path, true);
            if (item.Fingerprint == null)
            {
                if (Path.Exists(path)) throw SelectionChanged();
                continue;
            }
            await using var input = OpenDiscardFile(path);
            if (input.Length != item.Bytes || await FingerprintAsync(input, token).ConfigureAwait(false) != item.Fingerprint)
                throw SelectionChanged();
        }
    }

    public Task SaveReviewedAsync(SimpleSaveReview review, string message, CancellationToken token = default)
    {
        if (review.Repository != this) throw SelectionChanged();
        return SaveVersionCoreAsync(review.State, review.Files.Select(f => f.File.Path), message, review, token);
    }

    public async Task<SimpleIgnoreReason> ExplainIgnoreAsync(string path, CancellationToken token = default)
    {
        path = path.Replace('\\', '/');
        RegularWorkTreeFile(path, true);
        var tracked = await ReadAsync(["ls-files", "--cached", "-z", "--", path], token).ConfigureAwait(false);
        // check-ignore rejects Git's global --literal-pathspecs switch. Input is
        // one validated relative path, NUL-delimited to preserve spaces and Unicode.
        var result = await GitProcess.RunAsync(Root, ["check-ignore", "-v", "-z", "--no-index", "--stdin"],
            token, path + '\0', literalPathspecs: false).ConfigureAwait(false);
        if (result.ExitCode is not (0 or 1)) result.EnsureSuccess();
        var fields = result.Output.Split('\0');
        if (fields.Length < 4 || !int.TryParse(fields[1], out int line))
            return new(path, tracked.Length != 0, null, 0, null);
        return new(path, tracked.Length != 0, fields[0], line, fields[2]);
    }
}
