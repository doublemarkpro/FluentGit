using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace FluentGit.Core;

public sealed record MatrixBuildRecord(string Root, string Commit, string Hardware, string Configuration,
    string Tool, string ToolVersion, string ToolSha256, string[] Arguments, string Platform, DateTimeOffset Started,
    long DurationMs, int? ExitCode, bool Success, string? PackageDirectory, string? Version)
{
    public string? Compiler { get; init; }
    public string? CompilerVersion { get; init; }
    public string? CompilerSha256 { get; init; }
    public int LocalChanges { get; init; }
}

public sealed record MatrixTarget(string Configuration, EngineeringBuildPlan Plan, string? ArchiveVersion = null,
    string? Compiler = null);
public sealed record MatrixTool(string File, string Version, string Sha256);
public sealed class MatrixReview
{
    internal MatrixReview(GitRepository repo, MatrixTarget target, string commit, MatrixTool tool, MatrixTool? compiler,
        string[] arguments) => (Owner, Target, Commit, Tool, Compiler, Arguments) =
        (repo, target, commit, tool, compiler, Array.AsReadOnly(arguments));
    internal GitRepository Owner { get; }
    internal MatrixTarget Target { get; }
    public string Hardware => Target.Plan.Hardware;
    public string Configuration => Target.Configuration;
    public string Commit { get; }
    public MatrixTool Tool { get; }
    public MatrixTool? Compiler { get; }
    public IReadOnlyList<string> Arguments { get; }
    public string? ArchiveVersion => Target.ArchiveVersion;
    public string Destination => Target.Plan.Destination;
    public IReadOnlyList<string> Outputs => Array.AsReadOnly(Target.Plan.Outputs);
}

public sealed class BuildMatrixStore(string profile)
{
    private readonly string folder = Path.GetFullPath(profile);
    private string RecordsFolder => Path.Combine(folder, "build-history-v1");
    private static string Key(GitRepository repo) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(repo.Root).ToUpperInvariant()))) + ".json";
    public string ProjectFile(GitRepository repo) => Path.Combine(folder, "build-profiles", Key(repo));
    private string TargetsFile(GitRepository repo) => Path.Combine(folder, "build-targets-v1", Key(repo));

    // Suppress the entire argument vector for sensitive switches, including separate
    // name/value arguments. Never persist console output or enumerate the environment.
    private static readonly Regex PrivateArgument = new(
        @"password|passwd|secret|token|apikey|api[-_]key|access[-_]key|private[-_]key|authorization|credential|bearer|github_pat_|gh[pousr]_|://[^/]*@|(?:^|[-/])(?:pwd|pass|key)(?:[=: ]|$)|^-p(?:[= ]|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    public static bool Sensitive(IEnumerable<string> args) => args.Any(value => PrivateArgument.IsMatch(value));
    private static bool Valid(MatrixTarget target) =>
        target is { Configuration.Length: > 0, Plan: { Executable: not null, Hardware: not null, Tool: not null,
            Arguments: not null, Outputs: not null, Destination: not null } } &&
        target.Plan.Arguments.Concat(target.Plan.Outputs).All(arg => arg != null && arg.IndexOfAny(['\r', '\n', '\0']) < 0);

    public async Task<MatrixTarget[]> TargetsAsync(GitRepository repo, CancellationToken token = default)
    {
        var path = TargetsFile(repo);
        if (!File.Exists(path)) return [];
        var targets = await ReadAsync<MatrixTarget[]>(path, token).ConfigureAwait(false);
        if (targets.Length > 128 || targets.Any(t => !Valid(t))) throw Invalid();
        return targets;
    }

    public Task SaveTargetsAsync(GitRepository repo, MatrixTarget[] targets, CancellationToken token = default)
    {
        if (targets.Length > 128 || targets.Any(t => !Valid(t) || string.IsNullOrWhiteSpace(t.Plan.Hardware)))
            throw Invalid();
        if (targets.Any(t => Sensitive(t.Plan.Arguments)))
            throw new InvalidOperationException(L.Text("参数疑似包含密钥，未保存目标配置。"));
        return WriteAsync(TargetsFile(repo), targets, token);
    }

    public async Task<MatrixBuildRecord[]> RecordsAsync(CancellationToken token = default)
    {
        if (!Directory.Exists(RecordsFolder)) return [];
        var result = new List<MatrixBuildRecord>();
        foreach (string path in Directory.EnumerateFiles(RecordsFolder, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var record = await ReadAsync<MatrixBuildRecord>(path, token).ConfigureAwait(false);
                if (record is { Root: not null, Commit: not null, Tool: not null, ToolSha256.Length: 64, Arguments: not null,
                    Hardware: not null, Configuration: not null } && record.ToolSha256.All(Uri.IsHexDigit))
                    result.Add(record);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { }
        }
        return result.OrderByDescending(r => r.Started).ToArray();
    }

    private static InvalidDataException Invalid() => new(L.Text("构建目标配置无效。"));
    private static async Task<T> ReadAsync<T>(string path, CancellationToken token) where T : class
    {
        var file = new FileInfo(path);
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 4 * 1024 * 1024) throw Invalid();
        return JsonSerializer.Deserialize<T>(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false)) ?? throw Invalid();
    }

    private static async Task WriteAsync<T>(string path, T value, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = JsonSerializer.SerializeToUtf8Bytes(value);
        if (data.Length > 4 * 1024 * 1024) throw Invalid();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, data, token).ConfigureAwait(false);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    // Only inspect local executable metadata. Calling an arbitrary program with
    // --version would already execute code before the user approves the batch.
    private static async Task<MatrixTool> InspectAsync(GitRepository repo, string path, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new ArgumentException(L.Text("请选择仓库外的本机构建程序。"));
        var file = new FileInfo(path);
        for (FileSystemInfo? node = file; node != null; node = node is FileInfo f ? f.Directory : ((DirectoryInfo)node).Parent)
            if (node.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                node.FullName.Equals(Path.TrimEndingDirectorySeparator(repo.Root), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(L.Text("请选择仓库外的本机构建程序。"));
        var info = FileVersionInfo.GetVersionInfo(file.FullName);
        var version = string.IsNullOrWhiteSpace(info.ProductVersion) ? info.FileVersion : info.ProductVersion;
        return new(file.FullName, version ?? "", await EngineeringCatalog.FileDigestAsync(file.FullName, token).ConfigureAwait(false));
    }

    private static async Task<string> HeadAsync(GitRepository repo, RepositorySnapshot state, CancellationToken token) =>
        state.HasHead ? await repo.ResolveCommitAsync("HEAD", token).ConfigureAwait(false) : "";

    public async Task<MatrixReview[]> PrepareAsync(GitRepository repo, MatrixTarget[] selected, CancellationToken token = default)
    {
        if (selected.Length is 0 or > 128 || selected.Any(t => !Valid(t))) throw Invalid();
        if (repo.IsBare) throw Invalid();
        var snapshot = await repo.SnapshotAsync(token).ConfigureAwait(false);
        string commit = await HeadAsync(repo, snapshot, token).ConfigureAwait(false);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reviews = new List<MatrixReview>();
        foreach (var input in selected)
        {
            var plan = input.Plan with { Arguments = [.. input.Plan.Arguments], Outputs = [.. input.Plan.Outputs] };
            var target = input with { Plan = plan };
            if (string.IsNullOrWhiteSpace(target.Configuration) || !names.Add(plan.Hardware + "\n" + target.Configuration))
                throw new ArgumentException(L.Text("硬件型号与配置组合不能重复。"));
            var tool = await InspectAsync(repo, plan.Executable, token).ConfigureAwait(false);
            var compiler = string.IsNullOrWhiteSpace(target.Compiler) ? null :
                await InspectAsync(repo, target.Compiler, token).ConfigureAwait(false);
            var action = new CustomActionDefinition(Guid.NewGuid(), plan.Tool, CustomActionKind.Program,
                tool.File, plan.Arguments, false, repo.Root);
            var invocation = await repo.PrepareCustomActionAsync(action, new(Commit: target.ArchiveVersion == null ? null : commit), token)
                .ConfigureAwait(false);
            if (target.ArchiveVersion is string version &&
                !destinations.Add(await repo.CheckMatrixArchiveAsync(plan, version, commit, token).ConfigureAwait(false)))
                throw new InvalidOperationException(L.Text("多个目标使用了同一归档目录和版本，请分别设置。"));
            reviews.Add(new(repo, target, commit, tool, compiler, invocation.Arguments.ToArray()));
        }
        return reviews.ToArray();
    }

    public async Task<EngineeringBuildResult> RunAsync(MatrixReview review, CancellationToken token = default)
    {
        var repo = review.Owner;
        var state = await repo.SnapshotAsync(token).ConfigureAwait(false);
        if (await HeadAsync(repo, state, token).ConfigureAwait(false) != review.Commit ||
            await InspectAsync(repo, review.Tool.File, token).ConfigureAwait(false) != review.Tool ||
            review.Compiler is { } compiler && await InspectAsync(repo, compiler.File, token).ConfigureAwait(false) != compiler)
            throw new InvalidOperationException(L.Text("源码提交或工具已变更，请重新检查目标。"));
        var started = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        EngineeringBuildResult? result = null;
        try
        {
            result = await repo.BuildProjectAsync(review.Target.Plan, review.ArchiveVersion, token).ConfigureAwait(false);
            return result;
        }
        finally
        {
            var package = result?.Package;
            var success = result?.Command.ExitCode == 0 && (review.ArchiveVersion == null || package != null);
            var record = new MatrixBuildRecord(repo.Root, package?.Manifest.Commit ?? review.Commit, review.Hardware,
                review.Configuration, Path.GetFileName(review.Tool.File), review.Tool.Version, review.Tool.Sha256,
                Sensitive(review.Arguments) ? ["***"] : [.. review.Arguments],
                $"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture} · {RuntimeInformation.FrameworkDescription}",
                started, timer.ElapsedMilliseconds, result?.Command.ExitCode, success,
                package?.DirectoryPath, package?.Manifest.Version)
            {
                Compiler = Path.GetFileName(review.Compiler?.File), CompilerSha256 = review.Compiler?.Sha256,
                CompilerVersion = review.Compiler?.Version, LocalChanges = state.Changes.Count
            };
            try
            {
                await WriteAsync(Path.Combine(RecordsFolder, Guid.NewGuid().ToString("N") + ".json"), record,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (result == null && error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Preserve the original launch error or cancellation if recording it failed.
            }
        }
    }
}

public sealed partial class GitRepository
{
    internal async Task<string> CheckMatrixArchiveAsync(EngineeringBuildPlan plan, string version, string commit, CancellationToken token)
    {
        if (plan.Outputs.Length is 0 or > MaxArtifacts)
            throw new InvalidOperationException(L.Text("请列出要归档的构建产物，每行一个仓库内的相对路径。"));
        var source = await PinFirmwareSourceAsync("HEAD", token).ConfigureAwait(false);
        if (source.Commit != commit) throw new InvalidOperationException(L.Text("源码提交或工具已变更，请重新检查目标。"));
        await RequireCleanForArchiveAsync(source, token).ConfigureAwait(false);
        await CheckFirmwareSourceAsync(commit, version, token).ConfigureAwait(false);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName, ChecksumsName };
        foreach (var file in plan.Outputs) CheckArtifactName(names, Path.GetFileName(RegularWorkTreeFile(file, true)));
        return EnsureFirmwareOutputAvailable(FirmwareOutputRoot(plan.Destination), version, commit);
    }
}
