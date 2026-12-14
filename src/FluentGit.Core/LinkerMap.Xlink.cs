using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed record MemorySpan(string Name, long First, long Last)
{
    public long Bytes => Last - First + 1;
}

public sealed partial class LinkerMap
{
    public IReadOnlyList<MemorySpan> Layout => layout;
    private readonly List<MemorySpan> layout = [];
    public long? FlashCapacity { get; private set; }
    public long? RamCapacity { get; private set; }
    public long StackBytes => Items(MapGroup.Sections).GetValueOrDefault(Format == "Keil" ? "STACK" : "CSTACK");
    public long? LargestRamGap { get; private set; }
    public string Device { get; private set; } = "";
    private static readonly Regex Part = Pattern(@"^\s*Relative segment,\s+address:\s*([a-f\d]+)\s*-\s*([a-f\d]+)\s+\(0x([a-f\d]+) bytes?\)");
    private static readonly Regex Entry = Pattern(@"^\s+(\S+)\s+([a-f\d]{4,8})(?:\s|$)");
    private static readonly Regex Segment = Pattern(@"^(\S+(?: \d+)?)\s+([a-f\d]+)\s*-\s*([a-f\d]+)\s+([a-f\d]+)\s+(rel|com|abs)\b");
    private static readonly Regex Xcl = Pattern(@"-[ZP]\((DATA|CODE)\)([\w,]+)=([a-f0-9]+-[a-f0-9]+(?:,[a-f0-9]+-[a-f0-9]+)*)");
    private static readonly Regex DeviceXcl = Pattern(@"(?:lnk|boot|msp)(430[a-z]\w+)\.xcl\b");

    private static long Hex(string s) => long.Parse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    private void ReadXlink(string text, CancellationToken token)
    {
        Format = "IAR XLINK · MSP430";
        var options = new StringBuilder();
        string module = "", previous = "", kind = "";
        long start = 0, bytes = 0;
        bool inTable = false, inEntries = false;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.Length > 16384) continue;
            if (line.StartsWith('#') && line.EndsWith('#') && line.Length > 2 && options.Length < 262144)
            {
                // XLINK wraps long arguments at a fixed column, even in the middle of an address.
                if (line.Length >= 30 && line.AsSpan(1, 28).Trim().IsEmpty)
                    options.Append(line.AsSpan(29, line.Length - 30).TrimEnd());
                else options.Append(' ').Append(line.AsSpan(1, line.Length - 2).Trim());
                continue;
            }
            if (line.Contains("SEGMENTS IN ADDRESS ORDER", StringComparison.Ordinal)) inTable = true;
            if (inTable)
            {
                if (Segment.Match(line) is { Success: true } row)
                {
                    var span = new MemorySpan(row.Groups[1].Value, Size(row.Groups[2].Value), Size(row.Groups[3].Value));
                    if (span.Bytes <= 0 || span.Bytes != Size(row.Groups[4].Value) || span.Name.EndsWith("_AN", StringComparison.Ordinal)) continue;
                    layout.Add(span);
                    Add(MapGroup.Sections, span.Name, span.Bytes);
                }
                continue;
            }
            if (line.Contains("MODULE, NAME :", StringComparison.Ordinal))
            {
                module = line[(line.IndexOf(':') + 1)..].Trim();
                inEntries = false;
                bytes = 0;
            }
            if (Part.Match(line) is { Success: true } p)
            {
                kind = previous;
                start = Size(p.Groups[1].Value);
                bytes = Size(p.Groups[3].Value);
                inEntries = false;
                if (Size(p.Groups[2].Value) - start + 1 != bytes || kind.EndsWith("_AN", StringComparison.Ordinal)) bytes = 0;
                Add(MapGroup.Modules, module, bytes);
            }
            else if (line.TrimStart().StartsWith("----", StringComparison.Ordinal)) inEntries = false;
            else if ((line.Contains("ENTRY", StringComparison.Ordinal) || line.Contains("LOCAL", StringComparison.Ordinal)) && line.Contains("ADDRESS", StringComparison.Ordinal)) inEntries = true;
            else if (bytes > 0 && inEntries && Entry.Match(line) is { Success: true } e && Hex(e.Groups[2].Value) == start)
            {
                // One attributed part, not a second allocation for each alias or reference.
                string symbol = e.Groups[1].Value + (module.Length == 0 ? "" : " · " + module);
                if (kind.StartsWith("<CODE>", StringComparison.Ordinal) || kind is "CODE" or "ISR_CODE" or "MY_ISR_CODE" or "CSTART")
                    Add(MapGroup.Functions, symbol, bytes);
                if (kind is "DATA20_I" or "DATA20_N" or "DATA20_Z" or "DATA16_I" or "DATA16_N" or "DATA16_Z")
                    Add(MapGroup.Variables, symbol, bytes);
                bytes = 0;
            }
            previous = line.Trim();
        }
        ReadRanges(options.ToString());
    }

    private void ReadRanges(string options)
    {
        if (DeviceXcl.Match(options) is { Success: true } model) Device = "MSP" + model.Groups[1].Value.ToUpperInvariant();
        var rom = new List<MemorySpan>();
        var ram = new List<MemorySpan>();
        foreach (Match arg in Xcl.Matches(options))
        {
            bool data = arg.Groups[1].Value.Equals("DATA", StringComparison.OrdinalIgnoreCase);
            string names = arg.Groups[2].Value;
            if (data && !(names.Contains("DATA16_I") || names.Contains("DATA20_I"))) continue;
            if (!data && names is not ("CODE" or "INTVEC" or "RESET")) continue;
            foreach (var pair in arg.Groups[3].Value.Split(','))
            {
                if (pair.Split('-') is not [var a, var b] || a.Length is 0 or > 8 || b.Length is 0 or > 8 || Hex(b) < Hex(a)) continue;
                (data ? ram : rom).Add(new(names, Hex(a), Hex(b)));
            }
        }
        static long? Capacity(List<MemorySpan> ranges)
        {
            long next = 0, total = 0;
            foreach (var r in ranges.OrderBy(r => r.First))
            {
                total += Math.Max(0, r.Last + 1 - Math.Max(r.First, next));
                next = Math.Max(next, r.Last + 1);
            }
            return total > 0 ? total : null;
        }
        if (rom.Any(r => r.Name == "CODE")) FlashCapacity = Capacity(rom);
        RamCapacity = Capacity(ram);
        if (ram.Count != 1 || Totals == null) return;
        var bank = ram[0];
        long cursor = bank.First, gap = 0, allocated = 0;
        var holes = new List<MemorySpan>();
        foreach (var segment in layout.Where(s => s.First >= bank.First && s.Last <= bank.Last).OrderBy(s => s.First))
        {
            if (segment.First < cursor) return;
            if (cursor < segment.First) holes.Add(new(L.Text("未分配"), cursor, segment.First - 1));
            gap = Math.Max(gap, segment.First - cursor);
            allocated += segment.Bytes;
            cursor = segment.Last + 1;
        }
        // Don't advertise free space on a partial or inconsistent address table.
        if (allocated != Totals.Ram) return;
        if (cursor <= bank.Last) holes.Add(new(L.Text("未分配"), cursor, bank.Last));
        LargestRamGap = Math.Max(gap, bank.Last + 1 - cursor);
        layout.AddRange(holes);
        layout.Sort((a,b) => a.First.CompareTo(b.First));
    }
}
