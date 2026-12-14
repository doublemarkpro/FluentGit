using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public enum MapGroup { Functions, Modules, Sections, Variables }
public sealed record MapDelta(string Name, long? Before, long? After)
{
    public long Change => (After ?? 0) - (Before ?? 0);
}

public sealed partial class LinkerMap
{
    private const long Limit = 64 * 1024 * 1024;
    private readonly Dictionary<string, long>[] _items = [new(), new(), new(), new()];
    public string Format { get; private set; } = "";
    public EngineeringMemory? Totals { get; private set; }
    public IReadOnlyDictionary<string, long> Items(MapGroup group) => _items[(int)group];

    public IEnumerable<MapDelta> Compare(LinkerMap? before, MapGroup group)
    {
        var old = before?._items[(int)group];
        var next = _items[(int)group];
        // Missing tables do not imply that all functions in a firmware disappeared.
        if (next.Count == 0 || old?.Count == 0) return [];
        return next.Keys.Union(old?.Keys.AsEnumerable() ?? []).Select(name =>
            new MapDelta(name, old != null && old.TryGetValue(name, out long a) ? a : null,
                next.TryGetValue(name, out long b) ? b : null))
            .OrderByDescending(d => Math.Abs(d.Change)).ThenBy(d => d.Name, StringComparer.Ordinal);
    }

    public static async Task<LinkerMap> LoadAsync(string path, string? expectedSha256 = null, CancellationToken token = default)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        if (input.Length > Limit) throw new IOException(L.Text("请选择不超过 64 MB 的 MAP 文件。"));
        var bytes = new byte[input.Length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            if (expectedSha256 != null && !Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.Text("MAP 文件与固件清单校验值不一致。"));
            var text = SourceEncodingTools.FileText(bytes, PreviewEncoding.Auto);
            return Parse(Path.GetFileName(path), text, token);
        }, token).ConfigureAwait(false);
    }

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(300));
    private static readonly Regex Gnu = Pattern(@"^(\s*)(\.\S+)\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)(?:\s+(.+))?$");
    private static readonly Regex Region = Pattern(@"^\s*(\S+)\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)(?:\s+\S+)?$");
    private static readonly Regex Load = Pattern(@"^load address 0x([0-9a-f]+)");
    private static readonly Regex KeilSymbol = Pattern(@"^\s*(\S+)\s+0x[0-9a-f]+\s+(?:Thumb|ARM|A64)\s+Code\s+(\d+)\s+(.+?\.o(?:bj)?)\(");
    private static readonly Regex KeilRegion = Pattern(@"^\s*0x[0-9a-f]+\s+(?:0x[0-9a-f]+\s+)?0x([0-9a-f]+)\s+(?:Code|Data|Zero)\s+(?:RO|RW)\s+\d+\s+(?:\*\s+)?(\S+)\s+(.+)$");
    private static readonly Regex KeilTotal = Pattern(@"^\s*Total (ROM|RW) Size\s*\([^)]+\)\s+(\d+)\b");
    private static readonly Regex IarSymbol = Pattern(@"^\s*(\S+)\s+0x[0-9a-f']+\s+0x([0-9a-f']+)\s+Code\s+(?:Gb|Lc|Wk)\s+(\S+)");
    private static readonly Regex IarRegion = Pattern(@"^\s*(\.\S+)\s+(?:r[ow]\s+(?:code|data)|const|zero|data|uninit|inited)\s+0x[0-9a-f']+\s+0x([0-9a-f']+)\s+(\S+)");
    private static readonly Regex FunctionSection = Pattern(@"^\.(?:text[.$]|gnu\.linkonce\.t\.)(.+)$");

    private static long Size(string value, bool hex = true) =>
        long.TryParse(value.Replace("'", ""), hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out long n) &&
            n is >= 0 and <= 0x100000000 ? n : throw new InvalidDataException(L.Text("MAP 中的地址或大小超出范围。"));

    private static ulong Address(string value) => ulong.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    private void Add(MapGroup group, string key, long size)
    {
        var items = _items[(int)group];
        if (size > 0 && key.Length > 0) items[key] = checked(items.GetValueOrDefault(key) + size);
    }

    private static string Module(string path) => Path.GetFileName(path.Trim().Replace('\\', '/'));

    public static LinkerMap Parse(string file, string text, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var report = new LinkerMap { Totals = EngineeringMemory.Parse(file, text) };
        if (text.Contains("IAR Universal Linker", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("MSP430", StringComparison.OrdinalIgnoreCase))
        {
            report.ReadXlink(text, token);
            if (report.Totals == null && report._items.All(t => t.Count == 0))
                throw new InvalidDataException(L.Text("没有可识别的 MAP 用量或尺寸表。"));
            return report;
        }
        bool gnu = text.Contains("Linker script and memory map", StringComparison.OrdinalIgnoreCase);
        bool memory = false, linked = false;
        string? pending = null;
        long? flash = null, ram = null;
        var banks = new Dictionary<string, (ulong Origin, ulong Length)>(StringComparer.OrdinalIgnoreCase);
        var allocations = new List<(ulong Start, ulong End)>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            line = line.TrimEnd();
            if (line.Length == 0 || line.Length > 16384) { pending = null; continue; }
            if (gnu)
            {
                if (line == "Memory Configuration") { memory = true; continue; }
                if (line == "Linker script and memory map")
                {
                    memory = false;
                    linked = true;
                    report.Format = "GNU ld";
                    continue;
                }
                if (memory && Region.Match(line) is { Success: true } bank && bank.Groups[1].Value != "*default*")
                    banks[bank.Groups[1].Value] = (Address(bank.Groups[2].Value), Address(bank.Groups[3].Value));
                if (!linked) continue;
                if (line == "Cross Reference Table") break;
                if (pending != null && line.TrimStart().StartsWith("0x", StringComparison.Ordinal)) line = pending + " " + line;
                pending = null;
                if (line.TrimStart().StartsWith('.') && !line.TrimStart().Any(char.IsWhiteSpace)) { pending = line; continue; }
                if (Gnu.Match(line) is not { Success: true } row) continue;
                var name = row.Groups[2].Value;
                if (name.StartsWith(".debug", StringComparison.Ordinal) || name is ".comment" or ".ARM.attributes") continue;
                long bytes = Size(row.Groups[4].Value);
                if (bytes == 0) continue;
                string tail = row.Groups[5].Value;
                if (row.Groups[1].Length == 0)
                {
                    report.Add(MapGroup.Sections, name, bytes);
                    void Allocate(string raw)
                    {
                        var start = Address(raw);
                        allocations.Add((start, checked(start + (ulong)bytes)));
                    }
                    Allocate(row.Groups[3].Value);
                    if (Load.Match(tail) is { Success: true } load && !name.StartsWith(".bss", StringComparison.Ordinal) &&
                        !name.StartsWith(".noinit", StringComparison.Ordinal) && name is not ".heap" and not ".stack")
                        Allocate(load.Groups[1].Value);
                }
                else if (tail.Length > 0)
                {
                    var module = Module(tail);
                    report.Add(MapGroup.Modules, module, bytes);
                    if (FunctionSection.Match(name) is { Success: true } function)
                        report.Add(MapGroup.Functions, function.Groups[1].Value + " · " + module, bytes);
                }
                continue;
            }
            if (KeilTotal.Match(line) is { Success: true } total)
            {
                if (total.Groups[1].Value == "ROM") flash = Size(total.Groups[2].Value, false);
                else ram = Size(total.Groups[2].Value, false);
            }
            else if (KeilSymbol.Match(line) is { Success: true } symbol)
            {
                report.Format = "Keil";
                report.Add(MapGroup.Functions, symbol.Groups[1].Value + " · " + Module(symbol.Groups[3].Value), Size(symbol.Groups[2].Value, false));
            }
            else if (KeilRegion.Match(line) is { Success: true } section)
            {
                report.Format = "Keil";
                long bytes = Size(section.Groups[1].Value);
                report.Add(MapGroup.Sections, section.Groups[2].Value, bytes);
                report.Add(MapGroup.Modules, Module(section.Groups[3].Value), bytes);
            }
            else if (IarSymbol.Match(line) is { Success: true } entry)
            {
                report.Format = "IAR";
                report.Add(MapGroup.Functions, entry.Groups[1].Value + " · " + Module(entry.Groups[3].Value), Size(entry.Groups[2].Value));
            }
            else if (IarRegion.Match(line) is { Success: true } block)
            {
                report.Format = "IAR";
                long bytes = Size(block.Groups[2].Value);
                report.Add(MapGroup.Sections, block.Groups[1].Value, bytes);
                if (block.Groups[3].Value != "-") report.Add(MapGroup.Modules, Module(block.Groups[3].Value), bytes);
            }
        }
        if (report.Totals == null && flash != null && ram != null)
            report.Totals = new(file, "Keil", flash.Value, ram.Value);
        if (report.Totals == null && banks.Count == 2 && banks.ContainsKey("FLASH") && banks.ContainsKey("RAM") && allocations.Count > 0)
        {
            // Distinct output sections may overlap. Count their union, and include
            // explicitly listed load addresses as well as execution addresses.
            var ordered = allocations.OrderBy(a => a.Start).ToArray();
            long Bytes(string bank)
            {
                var (origin, length) = banks[bank];
                ulong position = origin, sum = 0;
                foreach (var (start, end) in ordered)
                {
                    if (start < origin || end - origin > length || end <= position) continue;
                    sum += end - Math.Max(start, position);
                    position = end;
                }
                return checked((long)sum);
            }
            if (ordered.All(a => banks.Values.Any(b => a.Start >= b.Origin && a.End - b.Origin <= b.Length)))
                report.Totals = new(file, "GNU ld", Bytes("FLASH"), Bytes("RAM"));
        }
        if (banks.TryGetValue("FLASH", out var flashBank)) report.FlashCapacity = checked((long)flashBank.Length);
        if (banks.TryGetValue("RAM", out var ramBank)) report.RamCapacity = checked((long)ramBank.Length);
        if (report.Totals != null) report.Format = report.Totals.Format;
        if (report.Totals == null && report._items.All(t => t.Count == 0))
            throw new InvalidDataException(L.Text("没有可识别的 MAP 用量或尺寸表。"));
        return report;
    }
}

public sealed record MemoryBudget(long Flash = 0, long Ram = 0, int WarningPercent = 0)
{
    public bool OverFlash(EngineeringMemory? used) => Flash > 0 && used?.Flash > Flash;
    public bool OverRam(EngineeringMemory? used) => Ram > 0 && used?.Ram > Ram;

    private static string Location(string profile, string root) => Path.Combine(profile, "memory-v1",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(root)).ToUpperInvariant()))) + ".json");

    public static async Task<MemoryBudget> ReadAsync(string profile, string root)
    {
        var path = Location(profile, root);
        if (!File.Exists(path)) return new();
        var saved = JsonSerializer.Deserialize<MemoryBudget>(await File.ReadAllBytesAsync(path).ConfigureAwait(false));
        return saved is { Flash: >= 0, Ram: >= 0, WarningPercent: >= 0 and <= 100 } ? saved : throw new InvalidDataException(L.Text("无效的内存预算。"));
    }

    public async Task SaveAsync(string profile, string root)
    {
        if (Flash < 0 || Ram < 0 || WarningPercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(Flash));
        string path = Location(profile, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(this)).ConfigureAwait(false);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
