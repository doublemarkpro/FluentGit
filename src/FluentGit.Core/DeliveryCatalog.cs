using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FluentGit.Core;

public sealed record DeliveryInput(string Customer, string Device, DateOnly Date, string Notes, string PrivateMemo);
public sealed record DeliveryRecord(Guid Id, DeliveryInput Input, string Project, string Version, string Commit,
    string Folder, string Sha256, DateTimeOffset RecordedUtc, string[] Files, string? Build);

public sealed class DeliveryCatalog(string profile)
{
    private readonly string store = Path.Combine(profile, "deliveries-v1");
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, MaxDepth = 20 };

    public async Task<DeliveryRecord[]> HistoryAsync(CancellationToken token = default)
    {
        if (!Directory.Exists(store)) return [];
        var result = new List<DeliveryRecord>();
        foreach (var file in Directory.EnumerateFiles(store, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException(L.Text("交付记录过大。"));
            var item = JsonSerializer.Deserialize<DeliveryRecord>(await File.ReadAllBytesAsync(file, token).ConfigureAwait(false), Format);
            if (item is not { Input.Customer.Length: > 0, Input.Device.Length: > 0, Input.PrivateMemo: not null, Project: not null,
                    Version: not null, Commit.Length: 40 or 64, Sha256.Length: 64, Files: not null, Folder: not null }
                || !Path.IsPathFullyQualified(item.Folder) || item.Id.ToString("N") != Path.GetFileNameWithoutExtension(file))
                throw new InvalidDataException(L.Text("交付记录无效。"));
            result.Add(item);
        }
        return result.OrderByDescending(d => d.Input.Date).ThenByDescending(d => d.RecordedUtc).ToArray();
    }

    public static bool Matches(EngineeringEntry entry, MatrixBuildRecord build) =>
        build.Success && build.Commit == entry.Manifest.Commit && build.Version == entry.Manifest.Version &&
        string.Equals(entry.Root, build.Root, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.TrimEndingDirectorySeparator(entry.Package.DirectoryPath),
            build.PackageDirectory == null ? null : Path.TrimEndingDirectorySeparator(build.PackageDirectory), StringComparison.OrdinalIgnoreCase);

    public static async Task<bool> VerifyDeliveryAsync(DeliveryRecord item, CancellationToken token = default)
    {
        string file = Path.Combine(item.Folder, "firmware.zip");
        return File.Exists(file) && string.Equals(await EngineeringCatalog.FileDigestAsync(file, token).ConfigureAwait(false),
            item.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<DeliveryRecord> CreateAsync(EngineeringEntry entry, DeliveryInput input, MatrixBuildRecord? build,
        string parent, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(input.Customer) || string.IsNullOrWhiteSpace(input.Device) ||
            input.Customer.Length > 160 || input.Device.Length > 160 || input.PrivateMemo.Length > 2000 || input.Notes.Length > 16000 ||
            (build != null && !Matches(entry, build))) throw new InvalidOperationException(L.Text("请核对客户、设备型号和关联构建记录。"));
        var source = Path.GetFullPath(entry.Package.DirectoryPath);
        var output = Path.GetFullPath(parent);
        if (!Directory.Exists(output) || Path.TrimEndingDirectorySeparator(output).Equals(Path.TrimEndingDirectorySeparator(source), StringComparison.OrdinalIgnoreCase)
            || output.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("请在固件原目录之外选择输出位置。"));
        var repo = await GitRepository.OpenAsync(entry.Root, token).ConfigureAwait(false);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(entry.Root), Path.TrimEndingDirectorySeparator(repo.Root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("此目录已不是仓库根目录。"));
        var verified = await repo.VerifyFirmwareAsync(source, token).ConfigureAwait(false);
        var manifest = verified.Manifest;
        // Recheck the exact artifact selection the user reviewed, even for a valid replacement package.
        if (manifest.Commit != entry.Manifest.Commit || manifest.Version != entry.Manifest.Version ||
            manifest.Project != entry.Manifest.Project || manifest.Target != entry.Manifest.Target ||
            manifest.CreatedUtc != entry.Manifest.CreatedUtc || !manifest.Artifacts.SequenceEqual(entry.Manifest.Artifacts))
            throw new InvalidOperationException(L.Text("固件包已变化，请重新导入并核对。"));

        var id = Guid.NewGuid();
        var destination = Path.Combine(output, $"FluentGit-{input.Date:yyyyMMdd}-{id.ToString("N")[..8]}");
        string stage = Path.Combine(output, ".delivery-" + id.ToString("N"));
        string record = Path.Combine(store, id.ToString("N") + ".json");
        Directory.CreateDirectory(store);
        Directory.CreateDirectory(stage);
        try
        {
            string zip = Path.Combine(stage, "firmware.zip");
            var checksums = new StringBuilder();
            await using (var target = new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            using (var archive = new ZipArchive(target, ZipArchiveMode.Create, true, Encoding.UTF8))
            {
                async Task WriteAsync(string name, byte[] bytes, bool checksum = true)
                {
                    await using var part = archive.CreateEntry(name).Open();
                    await part.WriteAsync(bytes, token).ConfigureAwait(false);
                    if (checksum) checksums.Append(Convert.ToHexStringLower(SHA256.HashData(bytes))).Append("  ").Append(name).Append('\n');
                }
                foreach (var item in manifest.Artifacts)
                {
                    token.ThrowIfCancellationRequested();
                    string path = Path.Combine(source, item.Name);
                    if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                        throw new InvalidDataException(L.Text("固件发布目录仅支持普通文件。"));
                    await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                    await using var part = archive.CreateEntry("artifacts/" + item.Name).Open();
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] buffer = new byte[65536];
                    int count;
                    while ((count = await file.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        digest.AppendData(buffer, 0, count);
                        await part.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    }
                    if (Convert.ToHexStringLower(digest.GetHashAndReset()) != item.Sha256)
                        throw new InvalidDataException(L.Text("固件包已变化，请重新导入并核对。"));
                    checksums.Append(item.Sha256).Append("  artifacts/").Append(item.Name).Append('\n');
                }
                // Customer, internal memo, local paths and command arguments never enter the ZIP metadata.
                var info = new { manifest.Project, manifest.Version, manifest.Target, manifest.Commit, manifest.Artifacts,
                    input.Device, input.Date, Build = build == null ? null : new { build.Hardware, build.Configuration,
                        Tool = Path.GetFileName(build.Tool), build.ToolVersion, build.ToolSha256, build.Started, build.DurationMs,
                        Compiler = Path.GetFileName(build.Compiler), build.CompilerVersion, build.CompilerSha256, build.LocalChanges } };
                await WriteAsync("delivery.json", JsonSerializer.SerializeToUtf8Bytes(info, Format)).ConfigureAwait(false);
                await WriteAsync("RELEASE_NOTES.md", Encoding.UTF8.GetBytes(input.Notes)).ConfigureAwait(false);
                await WriteAsync("SHA256SUMS", Encoding.UTF8.GetBytes(checksums.ToString()), false).ConfigureAwait(false);
            }
            string sha = await EngineeringCatalog.FileDigestAsync(zip, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(zip + ".sha256", sha + "  firmware.zip\n", token).ConfigureAwait(false);
            var saved = new DeliveryRecord(id, input, manifest.Project, manifest.Version, manifest.Commit, destination, sha,
                DateTimeOffset.UtcNow, manifest.Artifacts.Select(a => a.Name).ToArray(),
                build == null ? null : $"{build.Hardware} · {build.Configuration} · {build.ToolVersion}");
            await File.WriteAllBytesAsync(record + ".tmp", JsonSerializer.SerializeToUtf8Bytes(saved, Format), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
            try { File.Move(record + ".tmp", record); }
            catch (IOException error) { throw new IOException(L.Format($"交付包已生成，但本机记录未保存。请保留目录 {destination}"), error); }
            return saved;
        }
        finally
        {
            File.Delete(record + ".tmp");
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }
}
