using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

// Only recognize linker summaries with known units. Flash and RAM are estimates for
// load and execution regions, not the on-disk length of a BIN/HEX or the device size.
public sealed record EngineeringMemory(string MapFile, string Format, long Flash, long Ram)
{
    public static EngineeringMemory? Parse(string file, string contents)
    {
        static long? Value(string text) => long.TryParse(text.Replace(",", "").Replace(" ", ""),
            NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes <= long.MaxValue / 4 ? bytes : null;
        Match Find(string pattern) => Regex.Match(contents, pattern, RegexOptions.IgnoreCase |
            RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        // armlink pads RW to the width of ROM. Its ROM total also accounts for compressed RW data.
        long? ArmTotal(string kind) => Value(Find(@"^[ \t]*Total[ \t]+" + kind +
            @"[ \t]+Size[ \t]*\([^)\r\n]+\)[ \t]+([0-9]+)(?=[ \t]*(?:\(|\r?$))").Groups[1].Value);
        if (ArmTotal("ROM") is long armRom && ArmTotal("RW") is long armRam)
            return new(file, "Keil", armRom, armRam);
        var keil = Find(@"Program Size:\s*Code=(\d+)\s+RO-data=(\d+)\s+RW-data=(\d+)\s+ZI-data=(\d+)");
        if (keil.Success && Value(keil.Groups[1].Value) is long code && Value(keil.Groups[2].Value) is long ro &&
            Value(keil.Groups[3].Value) is long rw && Value(keil.Groups[4].Value) is long zi)
            return new(file, "Keil", code + ro + rw, rw + zi);

        long? Iar(string kind) => Value(Find(@"^[ \t]*([0-9][0-9, ]*)[ \t]+bytes?[ \t]+of[ \t]+" + kind +
            @"[ \t]+memory\b").Groups[1].Value);
        if (Iar(@"readonly[ \t]+code") is long rom && Iar(@"readonly[ \t]+data") is long constants &&
            Iar(@"readwrite[ \t]+data") is long data)
            return new(file, "IAR", rom + constants, data);

        if (contents.Contains("IAR Universal Linker", StringComparison.OrdinalIgnoreCase) &&
            contents.Contains("MSP430", StringComparison.OrdinalIgnoreCase) &&
            Iar("CODE") is long program && Iar("CONST") is long constant && Iar("DATA") is long xram)
            return new(file, "IAR XLINK · MSP430", program + constant, xram);

        long? Region(string name)
        {
            var row = Find(@"^[ \t]*" + name + @":[ \t]+(\d+)[ \t]+(B|KB|MB)[ \t]+\d+[ \t]+(?:B|KB|MB)\b");
            if (!row.Success || Value(row.Groups[1].Value) is not long amount || amount > long.MaxValue / 1048576) return null;
            return amount * (row.Groups[2].Value.ToUpperInvariant() switch { "KB" => 1024, "MB" => 1048576, _ => 1 });
        }
        return Region("FLASH") is long flash && Region("RAM") is long ram ? new(file, "GNU ld", flash, ram) : null;
    }
}

public sealed record EngineeringEntry(string Root, FirmwarePackage Package, DateTimeOffset VerifiedUtc, EngineeringMemory[] Memory)
{
    public FirmwareManifest Manifest => Package.Manifest;

    public IEnumerable<string> MatchesSha(string sha) =>
        Manifest.Artifacts.Where(a => a.Sha256.Equals(sha, StringComparison.OrdinalIgnoreCase)).Select(a => a.Name);

    public bool Matches(string text)
    {
        string term = text.Trim();
        bool Has(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        return Has(Manifest.Project) || Has(Manifest.Target) || Has(Manifest.Commit) || Has(Manifest.Version) ||
            Manifest.Artifacts.Any(a => Has(a.Name) || Has(a.Sha256));
    }

    public IEnumerable<(EngineeringEntry Entry, EngineeringMemory Usage)> Trend(IEnumerable<EngineeringEntry> entries, EngineeringMemory map) =>
        entries.Where(e => string.Equals(Root, e.Root, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Manifest.Target, e.Manifest.Target, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Manifest.CreatedUtc)
            .SelectMany(e => e.Memory.Where(m => m.Format == map.Format && m.MapFile.Equals(map.MapFile, StringComparison.OrdinalIgnoreCase))
                .Select(m => (e, m)));
}

// This is a local, rebuildable index. Nothing from the profile goes into exported firmware.
public sealed partial class EngineeringCatalog(string profile)
{
    private static long revision;
    public static long Revision => Interlocked.Read(ref revision);
    private readonly string location = Path.Combine(Path.GetFullPath(profile), "firmware-v1");
    private static readonly JsonSerializerOptions Format = new() { IgnoreReadOnlyProperties = true };
    private static string Key(string path) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant()))) + ".json";
    private string PathFor(EngineeringEntry entry) => Path.Combine(location, Key(entry.Package.DirectoryPath));

    public async Task<IReadOnlyList<EngineeringEntry>> EntriesAsync(CancellationToken token = default)
    {
        if (!Directory.Exists(location)) return [];
        var rows = new List<EngineeringEntry>();
        foreach (var path in Directory.EnumerateFiles(location, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var file = new FileInfo(path);
                if (file.Length > 3 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var entry = JsonSerializer.Deserialize<EngineeringEntry>(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false), Format);
                if (entry is not { Root: not null, Package.DirectoryPath: not null, Package.Manifest:
                    { Project: not null, Target: not null, Version: not null, Commit.Length: 40 or 64, Artifacts.Length: > 0 }, Memory: not null } ||
                    !Path.IsPathFullyQualified(entry.Root) || !Path.IsPathFullyQualified(entry.Package.DirectoryPath) ||
                    entry.Manifest.Artifacts.Any(a => a is not { Name: not null, Sha256.Length: 64 }) ||
                    entry.Memory.Any(m => m is not { MapFile: not null, Format: not null }) ||
                    !entry.Manifest.Commit.All(Uri.IsHexDigit) || !PathFor(entry).Equals(path, StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(entry);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A broken cache entry is isolated from the remaining releases.
            }
        }
        return rows.OrderByDescending(e => e.Manifest.CreatedUtc).ToArray();
    }

    public void Forget(EngineeringEntry entry)
    {
        File.Delete(PathFor(entry));
        Interlocked.Increment(ref revision);
    }

    public static async Task<string> FileDigestAsync(string path, CancellationToken token = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
    }

    public async Task<EngineeringEntry> ImportAsync(GitRepository repo, string directory, CancellationToken token = default)
    {
        var package = await repo.VerifyFirmwareAsync(directory, token).ConfigureAwait(false);
        var usage = new List<EngineeringMemory>();
        foreach (var art in package.Manifest.Artifacts.Where(a => a.Name.EndsWith(".map", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(package.DirectoryPath, art.Name);
            if (art.Bytes > 64 * 1024 * 1024 || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            await using var map = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
            if (map.Length != art.Bytes) continue;
            var bytes = new byte[map.Length];
            await map.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != art.Sha256) continue;
            try
            {
                if (LinkerMap.Parse(art.Name, SourceEncodingTools.FileText(bytes, PreviewEncoding.Auto), token).Totals is { } stats)
                    usage.Add(stats);
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or InvalidDataException or OverflowException or FormatException) { /* Unknown format. The verified archive can still be indexed. */ }
        }
        var entry = new EngineeringEntry(repo.Root, package, DateTimeOffset.UtcNow, usage.ToArray());
        Directory.CreateDirectory(location);
        var temp = Path.Combine(location, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(entry, Format), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, PathFor(entry), true);
            Interlocked.Increment(ref revision);
        }
        finally { File.Delete(temp); }
        return entry;
    }
}
