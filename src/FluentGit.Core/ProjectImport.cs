using System.Text;

namespace FluentGit.Core;

public enum SourceEncoding { NotSource, Ascii, Utf8, Legacy, Unknown }

public sealed record ImportFile(string Path, SimpleFileKind Kind, SourceEncoding Encoding, long Size, DateTime Modified,
    string? ExistingEncoding)
{
    public bool IsRule => Kind is not (SimpleFileKind.Output or SimpleFileKind.Sensitive) &&
        System.IO.Path.GetFileName(Path) is ".gitignore" or ".gitattributes";
    public bool Suggested => IsRule || Kind == SimpleFileKind.Project ||
        Kind == SimpleFileKind.Other && System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".md" or ".txt" or ".rst";
}

public sealed record ImportOptions(IReadOnlySet<string> Selected, bool ShareIgnore, string Encoding, bool AllSources,
    ImportTemplate? Template = null);
public sealed record ImportRules(string[] Shared, string[] Local, string[] Attributes)
{
    public const string IgnoreName = ".gitignore";
    public int AddedFiles(IReadOnlySet<string> files) =>
        (Shared.Length > 0 && !files.Contains(IgnoreName) ? 1 : 0) +
        (Attributes.Length > 0 && !files.Contains(AttributeDocument.FileName) ? 1 : 0);
}

public sealed partial class ProjectImport
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Encoding Gbk = SourceEncodingTools.Gbk;
    public string Root { get; }
    public SimpleProject Project { get; }
    public IReadOnlyList<ImportFile> Files { get; }
    public int Skipped { get; }
    public string Name { get; }
    public string Email { get; }
    public const string Keep = "";
    public string SuggestedEncoding => Files.Any(f => f.Suggested && f.Encoding == SourceEncoding.Legacy && f.ExistingEncoding == null)
        ? "GB2312" : Keep;

    private ProjectImport(string root, SimpleProject project, IReadOnlyList<ImportFile> files, int skipped,
        (string Name, string Email) identity)
    {
        Root = root;
        Project = project;
        Files = files;
        Skipped = skipped;
        (Name, Email) = identity;
    }

    private static bool HasGit(string directory) =>
        Path.Exists(Path.Combine(directory, ".git")) ||
        File.Exists(Path.Combine(directory, "HEAD")) && Directory.Exists(Path.Combine(directory, "objects"));

    public static async Task<GitRepository?> ExistingAsync(string path, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException(L.Text("请选择已有工程的完整目录。"));
        var root = new DirectoryInfo(path);
        for (var dir = root; dir != null; dir = dir.Parent)
        {
            token.ThrowIfCancellationRequested();
            if (dir.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.Text("请选择工程目录，不能直接导入 Git 的内部目录。"));
            if (HasGit(dir.FullName)) return await GitRepository.OpenAsync(dir.FullName, token).ConfigureAwait(false);
        }
        // Also catch linked worktrees and repository formats unknown to this version.
        var check = await GitProcess.RunAsync(root.FullName, ["rev-parse", "--absolute-git-dir"], token).ConfigureAwait(false);
        if (check.ExitCode == 0) return await GitRepository.OpenAsync(root.FullName, token).ConfigureAwait(false);
        return null;
    }

    private static async Task RequireNewAsync(string root, CancellationToken token)
    {
        if (await ExistingAsync(root, token).ConfigureAwait(false) != null)
            throw new InvalidOperationException(L.Text("当前目录已属于 Git 仓库，请直接打开。"));
        if (Path.GetPathRoot(root) == root || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(L.Text("请选择普通的工程文件夹，不能导入磁盘根目录或链接。"));
    }

    // No git init, copies or edits in the selected tree during any preview.
    private static async Task<T> InspectAsync<T>(string root, Func<GitRepository, Task<T>> read, CancellationToken token)
    {
        await RequireNewAsync(root, token).ConfigureAwait(false);
        if (Path.GetFullPath(Path.GetTempPath()).StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("请选择具体工程，不能导入整个系统临时目录。"));
        using var scratch = new ImportScratch(Directory.CreateTempSubdirectory("FluentGit-review-"));
        return await read(await scratch.InitAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    public static Task<ProjectImport> ScanAsync(string path, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(L.Text("请选择已有工程的完整目录。"));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Task.Run(() => InspectAsync(root, async repo =>
        {
            // Let Git honor nested ignore files, global excludes and its usual path quoting.
            var result = await GitProcess.RunAsync(repo.Root,
                ["--work-tree=" + root, "ls-files", "--others", "--exclude-standard", "-z"], token).ConfigureAwait(false);
            var paths = result.EnsureSuccess().Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (!string.IsNullOrWhiteSpace(result.Error)) throw new IOException(result.Error.Trim());
            int skipped = 0;
            var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { [root] = true };
            bool Allowed(string dir)
            {
                if (folders.TryGetValue(dir, out bool allowed)) return allowed;
                var parent = Path.GetDirectoryName(dir);
                return folders[dir] = parent != null && Allowed(parent) && !HasGit(dir)
                    && !File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint);
            }
            var candidates = new List<string>();
            foreach (var name in paths)
            {
                token.ThrowIfCancellationRequested();
                var file = new FileInfo(Path.Combine(root, name));
                if (name.EndsWith('/') || !Allowed(file.DirectoryName!) || !file.Exists ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }
                candidates.Add(name);
            }
            if (candidates.Count == 0) throw new InvalidOperationException(L.Text("没有可导入的文件，请检查目录和已有忽略规则。"));
            var encodings = await repo.WorkingEncodingsAsync(string.Join('\0', candidates) + '\0', root, token).ConfigureAwait(false);
            var project = SimpleProject.Detect(candidates);
            var files = new List<ImportFile>();
            foreach (var name in candidates)
            {
                token.ThrowIfCancellationRequested();
                var file = new FileInfo(Path.Combine(root, name));
                var kind = project.Classify(name);
                var encoding = SourceEncoding.NotSource;
                if (kind != SimpleFileKind.Sensitive)
                {
                    bool source = IsSource(name) && file.Length <= 16 * 1024 * 1024;
                    byte[] bytes = new byte[(int)Math.Min(file.Length, source ? int.MaxValue : 65536)];
                    using var input = file.OpenRead();
                    input.ReadExactly(bytes);
                    if (GitRepository.ContainsCredential(bytes.AsSpan(0, Math.Min(bytes.Length, 65536))))
                        kind = SimpleFileKind.Sensitive;
                    else if (source) encoding = Detect(bytes);
                }
                var existing = encodings[name];
                files.Add(new(name, kind, encoding, file.Length, file.LastWriteTimeUtc,
                    existing is "UNSPECIFIED" or "UNSET" ? null : existing));
            }
            return new ProjectImport(root, project, files, skipped, await repo.IdentityAsync(token).ConfigureAwait(false));
        }, token), token);
    }

    private static bool IsSource(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".c" or ".h" or ".cpp" or ".hpp" or ".cc" or ".asm" or ".s" or ".cla" or ".cmd" or ".inc";

    private static SourceEncoding Detect(byte[] bytes)
    {
        if (bytes.Contains((byte)0)) return SourceEncoding.Unknown;
        if (!bytes.Any(b => b > 127)) return SourceEncoding.Ascii;
        try { Utf8.GetCharCount(bytes); return SourceEncoding.Utf8; }
        catch (DecoderFallbackException) { }
        try { Gbk.GetCharCount(bytes); return SourceEncoding.Legacy; }
        catch (DecoderFallbackException) { return SourceEncoding.Unknown; }
    }

    public string Preview(ImportFile file, string codec)
    {
        var path = CheckFile(file);
        byte[] buffer = new byte[(int)Math.Min(8192, file.Size)];
        using var input = File.OpenRead(path);
        input.ReadExactly(buffer);
        var decoder = SourceEncodingTools.Legacy(codec) || codec == Keep && file.Encoding == SourceEncoding.Legacy ? Gbk : Utf8;
        var chars = new char[decoder.GetMaxCharCount(buffer.Length)];
        int n = decoder.GetDecoder().GetChars(buffer, chars, file.Size == buffer.Length);
        var lines = new string(chars, 0, n).TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var at = Math.Max(0, Array.FindIndex(lines, s => s.Any(c => c > 127)) - 1);
        return string.Join('\n', lines.Skip(at).Take(4).Select(line => line.Length > 150 ? line[..150] + "…" : line));
    }

    // Use exact files for a mixed directory. A directory glob must never silently
    // capture a UTF-8 neighbor, binary file, or a file with explicit team settings.
    public ImportRules Rules(ImportOptions options)
    {
        var shared = new HashSet<string>();
        var local = new HashSet<string>();
        var attributes = new HashSet<string>();
        var selected = options.Selected;
        if (options.Encoding is not (Keep or "GB2312" or "GBK" or "UTF-8"))
            throw new ArgumentException(L.Text("不支持的编码。"));
        var protectedGlobs = Files.Where(f => selected.Contains(f.Path))
            .Select(f => GitRepository.SimpleIgnorePattern(f.Path, true)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files)
        {
            if (file.Kind == SimpleFileKind.Sensitive)
                local.Add(GitRepository.SimpleIgnorePattern(file.Path, false));
            else if (!selected.Contains(file.Path) && file.Kind is SimpleFileKind.Output or SimpleFileKind.Firmware)
            {
                var pattern = GitRepository.SimpleIgnorePattern(file.Path, file.Kind == SimpleFileKind.Output);
                if (protectedGlobs.Contains(pattern)) pattern = GitRepository.SimpleIgnorePattern(file.Path, false);
                (options.ShareIgnore ? shared : local).Add(pattern);
            }
        }
        if (options.Template is { } template)
            foreach (var path in template.IgnoredFiles(Files, selected))
                (options.ShareIgnore ? shared : local).Add(GitRepository.SimpleIgnorePattern(path, false));
        if (options.Encoding != Keep)
        {
            var legacyFolders = Files.Where(f => selected.Contains(f.Path) && f.Encoding == SourceEncoding.Legacy && f.ExistingEncoding == null)
                .Select(f => Path.GetDirectoryName(f.Path)).ToHashSet();
            var sources = Files.Where(f => IsSource(f.Path));
            foreach (var group in sources.GroupBy(f => (Folder: Path.GetDirectoryName(f.Path), Ext: Path.GetExtension(f.Path).ToLowerInvariant())))
            {
                var eligible = group.Where(f => selected.Contains(f.Path) && f.Kind != SimpleFileKind.Sensitive && f.ExistingEncoding == null && (options.AllSources ||
                    f.Encoding == SourceEncoding.Legacy || (f.Encoding == SourceEncoding.Ascii && legacyFolders.Contains(group.Key.Folder)))).ToArray();
                if (eligible.Length == 0) continue;
                bool glob = eligible.Length == group.Count();
                foreach (var file in eligible)
                {
                    var pattern = GitRepository.SimpleIgnorePattern(file.Path, glob);
                    // Git attributes require C quoting when a pattern contains spaces.
                    attributes.Add(AttributeDocument.QuotePattern(pattern) + " text working-tree-encoding=" + options.Encoding);
                }
            }
        }
        return new(shared.Order().ToArray(), local.Order().ToArray(), attributes.Order().ToArray());
    }
}
