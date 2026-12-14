using System.IO.Compression;
using System.Security.Cryptography;

namespace FluentGit.Core;

public sealed record EngineeringBuildPlan(string Tool, string Executable, string[] Arguments, string[] Outputs,
    string Destination, string Hardware);
public sealed record EngineeringBuildResult(CustomActionResult Command, FirmwarePackage? Package, string? ArchiveError);
public sealed record EngineeringPreflight(int LocalChanges, bool MatchesHead, bool TagExists, long Bytes);
public sealed record SourceZip(string FilePath, string Commit, int FileCount, string Sha256);

public sealed partial class GitRepository
{
    public async Task<EngineeringPreflight> CheckEngineeringReleaseAsync(FirmwareSource source, string version,
        IReadOnlyList<string> files, string destination, bool generateNotes, CancellationToken token = default)
    {
        var directory = FirmwareOutputRoot(destination);
        if (files.Count is 0 or > MaxArtifacts)
            throw new InvalidOperationException(L.Text("请选择 1 到 256 个编译产物。"));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName, ChecksumsName };
        if (generateNotes) names.Add(FirmwareReleaseNotes.FileName);
        long bytes = 0;
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            CheckArtifactName(names, Path.GetFileName(path));
            using var input = OpenFirmwareFile(path);
            bytes = checked(bytes + input.Length);
        }
        var tag = await CheckFirmwareSourceAsync(source.Commit, version, token).ConfigureAwait(false);
        EnsureFirmwareOutputAvailable(directory, version, source.Commit);
        var status = await StatusAsync(token).ConfigureAwait(false);
        var matches = status.HasHead && await ResolveCommitAsync("HEAD", token).ConfigureAwait(false) == source.Commit;
        await RecheckFirmwareSourceAsync(source, token).ConfigureAwait(false);
        return new(status.Files.Count, matches, tag, bytes);
    }

    private async Task RequireCleanForArchiveAsync(FirmwareSource head, CancellationToken token)
    {
        await RecheckFirmwareSourceAsync(head, token).ConfigureAwait(false);
        if ((await StatusAsync(token).ConfigureAwait(false)).Files.Count > 0 ||
            await CurrentOperationAsync(token).ConfigureAwait(false) != null)
            throw new InvalidOperationException(L.Text("自动归档需要干净的工作区。请先保存源码，并为构建产物配置忽略规则。"));
    }

    private static async Task<string> EngineeringFingerprintAsync(FileStream file, CancellationToken token)
    {
        string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
        return $"{File.GetLastWriteTimeUtc(file.Name).Ticks}-{digest}";
    }

    public async Task<EngineeringBuildResult> BuildProjectAsync(EngineeringBuildPlan plan, string? archiveVersion = null,
        CancellationToken token = default)
    {
        RequireWorkingTree();
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(plan.Executable) || plan.Executable.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException(L.Text("请选择仓库外的本机构建程序。"));
        var tool = Path.GetFullPath(plan.Executable);
        if (tool.StartsWith(Path.TrimEndingDirectorySeparator(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(tool) || File.GetAttributes(tool).HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException(L.Text("请选择仓库外的本机构建程序。"));
        // Reuse the cancelable custom-action job. Each line is a single argv element, with no shell evaluation.
        var action = new CustomActionDefinition(Guid.NewGuid(), plan.Tool, CustomActionKind.Program,
            tool, [.. plan.Arguments], false, Root);
        ValidateCustomAction(action);
        var outputs = plan.Outputs.ToArray();
        FirmwareSource? source = null;
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (archiveVersion != null)
        {
            if (outputs.Length is 0 or > MaxArtifacts)
                throw new InvalidOperationException(L.Text("请列出要归档的构建产物，每行一个仓库内的相对路径。"));
            var destination = FirmwareOutputRoot(plan.Destination);
            source = await PinFirmwareSourceAsync("HEAD", token).ConfigureAwait(false);
            await RequireCleanForArchiveAsync(source, token).ConfigureAwait(false);
            await CheckFirmwareSourceAsync(source.Commit, archiveVersion, token).ConfigureAwait(false);
            EnsureFirmwareOutputAvailable(destination, archiveVersion, source.Commit);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName, ChecksumsName };
            foreach (var relative in outputs)
            {
                string path = RegularWorkTreeFile(relative, true);
                CheckArtifactName(names, Path.GetFileName(path));
                if (!File.Exists(path)) continue;
                await using var file = OpenFirmwareFile(path);
                before.Add(path, await EngineeringFingerprintAsync(file, token).ConfigureAwait(false));
            }
        }
        var result = await RunCustomActionAsync(action, new(Commit: source?.Commit), token).ConfigureAwait(false);
        if (result.ExitCode != 0 || archiveVersion == null || source == null) return new(result, null, null);

        var locked = new List<FileStream>();
        try
        {
            await RequireCleanForArchiveAsync(source, token).ConfigureAwait(false);
            foreach (var relative in outputs)
            {
                var path = RegularWorkTreeFile(relative, true);
                if (!File.Exists(path)) throw new IOException(L.Format($"缺少构建产物：{relative}"));
                var file = OpenFirmwareFile(path);
                locked.Add(file);
                if (file.Length == 0 || before.TryGetValue(path, out var stamp) &&
                    await EngineeringFingerprintAsync(file, token).ConfigureAwait(false) == stamp)
                    throw new InvalidOperationException(L.Format($"产物为空或构建期间未更新，请重新构建：{relative}"));
            }
            var package = await ExportFirmwareAsync(source, archiveVersion, plan.Hardware,
                locked.Select(f => f.Name).ToArray(), plan.Destination, null, null, token, built: true).ConfigureAwait(false);
            return new(result, package, null);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or GitException or ArgumentException or UnauthorizedAccessException)
        {
            return new(result, null, e.Message);
        }
        finally { foreach (var stream in locked) stream.Dispose(); }
    }

    public async Task<SourceZip> ExportSourceZipAsync(FirmwareSource source, string destination,
        IReadOnlyCollection<string> exclusions, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        await CheckFirmwareCommitAsync(source.Commit, token).ConfigureAwait(false);
        await RecheckFirmwareSourceAsync(source, token).ConfigureAwait(false);
        var directory = FirmwareOutputRoot(destination);
        var output = Path.Combine(directory.FullName, "source-" + source.Commit[..12] + ".zip");
        if (Path.Exists(output)) throw new IOException(L.Text("同一提交的源码包已存在，请更换输出目录。"));
        var temporary = Path.Combine(directory.FullName, $".fluentgit-{Guid.NewGuid():N}.tmp");
        var args = new List<string> { "archive", "--format=zip", "--output=" + temporary, source.Commit, "--" };
        foreach (var raw in exclusions)
        {
            var pattern = raw.Trim().Replace('\\', '/').TrimEnd('/');
            if (pattern.Length == 0 || pattern.StartsWith('/') || pattern.Contains(':') || pattern.Any(char.IsControl) ||
                pattern.Split('/').Any(p => p is "" or "." or ".."))
                throw new ArgumentException(L.Text("请使用仓库相对路径或通配符，例如 build 或 **/*.map。"));
            // Only exclusions are accepted, never arbitrary user-supplied pathspec options.
            args.Add((pattern.IndexOfAny(['*', '?']) < 0 ? ":(exclude,literal)" : ":(exclude,glob)") + pattern);
        }
        try
        {
            await ReadAsync(args, token, literalPathspecs: false).ConfigureAwait(false);
            int count = 0;
            using (var archive = ZipFile.OpenRead(temporary))
            {
                foreach (var file in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var path = file.FullName.Replace('\\', '/');
                    if (path.Split('/').Any(p => p is "." or ".." || p.Contains(':')) || path.StartsWith('/'))
                        throw new InvalidDataException(L.Text("源码包中存在无效路径。"));
                    if (!path.EndsWith('/')) count++;
                }
            }
            if (count == 0) throw new InvalidOperationException(L.Text("筛选后没有可归档的文件。"));
            var digest = await EngineeringCatalog.FileDigestAsync(temporary, token).ConfigureAwait(false);
            await RecheckFirmwareSourceAsync(source, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, output);
            return new(output, source.Commit, count, digest);
        }
        finally { File.Delete(temporary); }
    }
}
