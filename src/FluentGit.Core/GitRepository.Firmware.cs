using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace FluentGit.Core;

public sealed record FirmwareArtifact(string Name, long Bytes, string Sha256);
public sealed record FirmwareManifest(int Format, string Project, string Target, string Version, string Commit,
    bool TaggedAtExport, DateTimeOffset CreatedUtc, FirmwareArtifact[] Artifacts)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Origin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FirmwareNotesBase? NotesBase { get; init; }
}
public sealed record FirmwarePackage(string DirectoryPath, FirmwareManifest Manifest, bool HasLocalTag);
public sealed record FirmwareSource(string Commit)
{
    internal string? Reference { get; init; }
    internal string? Branch { get; init; }
    internal string? ObjectId { get; init; }
}

public sealed partial class GitRepository
{
    private const string ManifestName = "manifest.json", ChecksumsName = "SHA256SUMS";
    private const int MaxArtifacts = 256;
    private static readonly JsonSerializerOptions FirmwareJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    public async Task<FirmwareSource> PinFirmwareSourceAsync(string reference, CancellationToken token = default)
    {
        string? branch = null;
        if (reference == "HEAD")
        {
            var sym = await GitProcess.RunAsync(Root, ["symbolic-ref", "-q", "HEAD"], token).ConfigureAwait(false);
            if (sym.ExitCode != 1) branch = sym.EnsureSuccess().TrimEnd();
        }
        else if (!reference.StartsWith("refs/tags/", StringComparison.Ordinal))
            throw new InvalidOperationException(L.Text("请在当前仓库中选择有效的源码提交。"));
        // Exact lookup avoids resolving a deleted tag as a different, similarly named ref.
        var id = (await ReadAsync(["show-ref", "--verify", "--hash", reference], token).ConfigureAwait(false)).TrimEnd();
        return new(await ResolveCommitAsync(id, token).ConfigureAwait(false))
        {
            Reference = reference, ObjectId = id, Branch = branch
        };
    }

    private async Task RecheckFirmwareSourceAsync(FirmwareSource source, CancellationToken token)
    {
        if (source.Reference is not { } reference) return;
        try
        {
            if (await PinFirmwareSourceAsync(reference, token).ConfigureAwait(false) == source) return;
        }
        catch (GitException) { /* A deleted ref also invalidates the selection. */ }
        throw new InvalidOperationException(L.Text("所选标签或当前分支已改变，请重新选择源码提交。"));
    }

    private async Task CheckFirmwareCommitAsync(string commit, CancellationToken token)
    {
        if (commit is { Length: 40 or 64 } && commit.All(char.IsAsciiHexDigit))
        {
            var result = await GitProcess.RunAsync(Root, ["rev-parse", "--verify", "--quiet", commit + "^{commit}"], token).ConfigureAwait(false);
            if (result.ExitCode == 0 && result.Output.TrimEnd() == commit) return;
            if (result.ExitCode > 1) result.EnsureSuccess();
        }
        throw new InvalidOperationException(L.Text("请在当前仓库中选择有效的源码提交。"));
    }

    private async Task<bool> CheckFirmwareSourceAsync(string commit, string version, CancellationToken token)
    {
        await CheckFirmwareCommitAsync(commit, token).ConfigureAwait(false);
        var tag = "refs/tags/" + version;
        if (string.IsNullOrWhiteSpace(version) || version.Length > 160 || version.StartsWith('-') ||
            version.Any(char.IsControl) || (await GitProcess.RunAsync(Root, ["check-ref-format", tag], token).ConfigureAwait(false)).ExitCode != 0)
            throw new InvalidOperationException(L.Text("版本号必须是有效的 Git 标签名，例如 v1.0.0。"));
        var found = await GitProcess.RunAsync(Root, ["show-ref", "--verify", "--quiet", tag], token).ConfigureAwait(false);
        if (found.ExitCode == 1) return false;
        found.EnsureSuccess();
        if (await ResolveCommitAsync(tag, token).ConfigureAwait(false) != commit)
            throw new InvalidOperationException(L.Format($"本地标签 {version} 指向其他提交，请核对源码版本。"));
        return true;
    }

    private static void CheckArtifactName(HashSet<string> names, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.Any(char.IsControl) || !names.Add(name))
            throw new InvalidDataException(L.Format($"产物文件名无效、重复或与清单重名：{name}"));
    }

    private static FileStream OpenFirmwareFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException(L.Text("固件发布目录仅支持普通文件。"));
        return new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static string FirmwareChecksums(byte[] json, FirmwareManifest manifest)
    {
        var text = new StringBuilder(Convert.ToHexStringLower(SHA256.HashData(json))).Append("  ").Append(ManifestName).Append('\n');
        foreach (var file in manifest.Artifacts)
            text.Append(file.Sha256).Append("  ").Append(file.Name).Append('\n');
        return text.ToString();
    }

    private DirectoryInfo FirmwareOutputRoot(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathFullyQualified(destination))
            throw new DirectoryNotFoundException(L.Text("请选择已有的输出目录。"));
        var parent = new DirectoryInfo(destination);
        if (!parent.Exists) throw new DirectoryNotFoundException(L.Text("请选择已有的输出目录。"));
        for (var dir = parent; dir != null; dir = dir.Parent)
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException(L.Text("输出路径含有链接或联接目录，请选择真实目录。"));
            if (dir.Name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                dir.FullName.Equals(_gitDirectory, StringComparison.OrdinalIgnoreCase) ||
                dir.FullName.Equals(_commonDirectory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.Text("请在 Git 管理目录之外保存归档文件。"));
        }
        return parent;
    }

    private static string EnsureFirmwareOutputAvailable(DirectoryInfo parent, string version, string commit)
    {
        var slug = new string(version.Take(60).Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' or '_' ? c : '_').ToArray());
        var output = Path.Combine(parent.FullName, $"firmware-{slug}-{commit[..9]}");
        if (Path.Exists(output)) throw new IOException(L.Text("该版本的输出目录已存在，请选择其他位置。"));
        return output;
    }

    // Stage beside the destination so a cancelled export cannot leave a partially published directory.
    // Only file names and the pinned object ID are exported, never local paths or remote URLs.
    public Task<FirmwarePackage> ExportFirmwareAsync(string commit, string version, string target,
        IReadOnlyList<string> inputs, string destination, CancellationToken token = default)
        => ExportFirmwareAsync(new FirmwareSource(commit), version, target, inputs, destination, token: token);

    public Task<FirmwarePackage> ExportFirmwareAsync(FirmwareSource source, string version, string target,
        IReadOnlyList<string> inputs, string destination, IProgress<string>? progress = null, CancellationToken token = default)
        => ExportFirmwareAsync(source, version, target, inputs, destination, null, progress, token);

    public async Task<FirmwarePackage> ExportFirmwareAsync(FirmwareSource source, string version, string target,
        IReadOnlyList<string> inputs, string destination, FirmwareReleaseNotes? notes, IProgress<string>? progress, CancellationToken token, bool built = false)
    {
        token.ThrowIfCancellationRequested();
        var commit = source.Commit;
        if (inputs.Count is 0 or > MaxArtifacts) throw new InvalidOperationException(L.Text("请选择 1 到 256 个编译产物。"));
        if (target.Length > 160) throw new InvalidOperationException(L.Text("硬件型号不能超过 160 个字符。"));
        var paths = inputs.Select(Path.GetFullPath).ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName, ChecksumsName };
        if (notes != null)
        {
            if (notes.Owner != this || notes.Source != source)
                throw new InvalidOperationException(L.Text("源码提交已改变，请重新预览发布说明。"));
            names.Add(FirmwareReleaseNotes.FileName);
            await RecheckFirmwareSourceAsync(notes.Baseline, token).ConfigureAwait(false);
        }
        foreach (var path in paths) CheckArtifactName(names, Path.GetFileName(path));
        var parent = FirmwareOutputRoot(destination);
        await RecheckFirmwareSourceAsync(source, token).ConfigureAwait(false);
        var tagged = await CheckFirmwareSourceAsync(commit, version, token).ConfigureAwait(false);
        var output = EnsureFirmwareOutputAvailable(parent, version, commit);
        var staging = parent.CreateSubdirectory(".fluentgit-" + Guid.NewGuid().ToString("N"));
        var moved = false;
        var locked = new List<FileStream>();
        try
        {
            // Hold all input handles together until verification finishes. A rebuild must not
            // replace a later artifact while an earlier one is still being copied.
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                locked.Add(OpenFirmwareFile(path));
            }
            var artifacts = new List<FirmwareArtifact>();
            foreach (var input in locked)
            {
                var name = Path.GetFileName(input.Name);
                progress?.Report(name);
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                artifacts.Add(new(name, input.Length, hash));
                input.Position = 0;
                await using var file = new FileStream(Path.Combine(staging.FullName, name), FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous);
                await input.CopyToAsync(file, token).ConfigureAwait(false);
            }
            if (notes != null)
            {
                // Persist exactly the bytes previewed, even if the user has since switched languages.
                var content = Encoding.UTF8.GetBytes(notes.Markdown);
                await File.WriteAllBytesAsync(Path.Combine(staging.FullName, FirmwareReleaseNotes.FileName), content, token).ConfigureAwait(false);
                artifacts.Add(new(FirmwareReleaseNotes.FileName, content.Length, Convert.ToHexStringLower(SHA256.HashData(content))));
            }
            var manifest = new FirmwareManifest(1, new DirectoryInfo(Root).Name, target, version, commit, tagged,
                DateTimeOffset.UtcNow, artifacts.ToArray()) { NotesBase = notes?.NotesBase, Origin = built ? "build" : "manual" };
            var json = JsonSerializer.SerializeToUtf8Bytes(manifest, FirmwareJson);
            await File.WriteAllBytesAsync(Path.Combine(staging.FullName, ManifestName), json, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(staging.FullName, ChecksumsName), FirmwareChecksums(json, manifest), token).ConfigureAwait(false);
            var verified = await VerifyFirmwareAsync(staging.FullName, token).ConfigureAwait(false);
            if (verified.HasLocalTag != tagged)
                throw new InvalidOperationException(L.Text("导出期间标签已改变，请重新检查后再试。"));
            if (notes != null) await RecheckFirmwareSourceAsync(notes.Baseline, token).ConfigureAwait(false);
            await RecheckFirmwareSourceAsync(source, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging.FullName, output);
            moved = true;
            return new(output, manifest, tagged);
        }
        finally
        {
            foreach (var file in locked) file.Dispose();
            if (!moved) staging.Delete(recursive: true);
        }
    }

    public async Task<FirmwarePackage> VerifyFirmwareAsync(string directory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var folder = Path.GetFullPath(directory);
        async Task<byte[]> ReadMetadataAsync(string name)
        {
            await using var stream = OpenFirmwareFile(Path.Combine(folder, name));
            if (stream.Length is 0 or > 1024 * 1024) throw new InvalidDataException(L.Text("固件清单无效或版本不受支持。"));
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return bytes;
        }
        var json = await ReadMetadataAsync(ManifestName).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<FirmwareManifest>(json, FirmwareJson);
        if (manifest is not { Format: 1, Artifacts.Length: > 0, Project: not null, Target: not null } ||
            manifest.Artifacts.Length > MaxArtifacts + (manifest.NotesBase == null ? 0 : 1) ||
            manifest.Artifacts.Any(a => a == null) ||
            manifest.NotesBase != null && !manifest.Artifacts.Any(a => a.Name == FirmwareReleaseNotes.FileName))
            throw new InvalidDataException(L.Text("固件清单无效或版本不受支持。"));
        var checksums = await ReadMetadataAsync(ChecksumsName).ConfigureAwait(false);
        if (!checksums.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(FirmwareChecksums(json, manifest))))
            throw new InvalidDataException(L.Text("清单与 SHA256SUMS 不一致。"));

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName, ChecksumsName };
        foreach (var file in manifest.Artifacts) CheckArtifactName(names, file.Name);
        if (Directory.EnumerateFileSystemEntries(folder).Any(path => !names.Contains(Path.GetFileName(path))))
            throw new InvalidDataException(L.Text("目录中含有清单之外的文件，请核对发布内容。"));
        foreach (var file in manifest.Artifacts)
        {
            await using var stream = OpenFirmwareFile(Path.Combine(folder, file.Name));
            if (stream.Length != file.Bytes ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) != file.Sha256)
                throw new InvalidDataException(L.Format($"文件大小或 SHA256 校验失败：{file.Name}"));
        }
        var tagged = await CheckFirmwareSourceAsync(manifest.Commit, manifest.Version, token).ConfigureAwait(false);
        if (manifest.TaggedAtExport && !tagged)
            throw new InvalidOperationException(L.Text("导出时使用的版本标签在当前仓库中不存在，请先获取或恢复该标签。"));
        if (manifest.NotesBase is { } baseline)
            await CheckFirmwareNotesBaseAsync(baseline, manifest.Commit, token).ConfigureAwait(false);
        return new(folder, manifest, tagged);
    }

    public async Task<Uri?> FirmwareReleasePageAsync(string remote, CancellationToken token = default)
    {
        try
        {
            var slug = await GitHubSlugAsync(remote, token).ConfigureAwait(false);
            var fetch = Lines(await ReadAsync(["remote", "get-url", "--all", remote], token).ConfigureAwait(false));
            var push = Lines(await ReadAsync(["remote", "get-url", "--push", "--all", remote], token).ConfigureAwait(false));
            // Only offer a handoff for an unambiguous GitHub project. Git may rewrite
            // configured addresses or use a different push destination.
            if (fetch.Length != 1 || push.Length != 1 || !SameProject(fetch[0]) || !SameProject(push[0])) return null;
            return new($"https://github.com/{slug}/releases/new");

            bool SameProject(string address)
            {
                var url = address.TrimEnd('/');
                return new[] { "https://github.com/", "git@github.com:", "ssh://git@github.com/" }.Any(prefix =>
                    url.Equals(prefix + slug, StringComparison.OrdinalIgnoreCase) ||
                    url.Equals(prefix + slug + ".git", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception ex) when (ex is GitException or InvalidOperationException) { return null; }
    }
}
