using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed partial class LinkerMap
{
    // armlink lists symbols first, followed by load/execution regions and their input sections.
    private sealed class ArmRegions
    {
        private static readonly Regex Symbol = Pattern(
            @"^\s*(\S+)\s+0x([0-9a-f]+)\s+((?:Thumb|ARM|A64)\s+Code|Data)\s+(\d+)\s+(.+?\.o(?:bj)?)\(");
        private static readonly Regex Header = Pattern(
            @"^\s*(Load|Execution)\s+Region\s+(\S+)\s+\((?:Exec\s+)?Base:\s*0x([0-9a-f]+),\s*" +
            @"(?:Load\s+base:\s*(?:0x[0-9a-f]+|-),\s*)?Size:\s*0x([0-9a-f]+),\s*Max:\s*0x([0-9a-f]+)\b");
        private static readonly Regex Compressed = Pattern(@"COMPRESSED\[0x([0-9a-f]+)\]");
        // Older reports omit the load-address column. Zero-initialized sections often have a dash.
        private static readonly Regex Section = Pattern(
            @"^\s*0x([0-9a-f]+)\s+(?:(?:0x[0-9a-f]+|-)\s+)?0x([0-9a-f]+)\s+" +
            @"(?:Code|Data|Zero)\s+(RO|RW|XO)\s+\d+\s+(?:\*\s+)?(\S+)\s+(.+)$");
        private static readonly Regex RamName = Pattern(@"^(?:RW_)?(?:I?RAM|SRAM)\d*$");
        private sealed record Bank(string Name, long Start, long Used, long Max)
        {
            public long End => Start + Used;
        }
        private readonly List<Bank> loads = [], ram = [];
        private readonly List<MemorySpan> writable = [], variables = [];

        public bool Read(string line, LinkerMap map)
        {
            if (Header.Match(line) is { Success: true } header)
            {
                var g = header.Groups;
                bool load = g[1].Value.Equals("Load", StringComparison.OrdinalIgnoreCase);
                long used = load && Compressed.Match(line) is { Success: true } compressed
                    ? Size(compressed.Groups[1].Value) : Size(g[4].Value);
                var bank = new Bank(g[2].Value, Size(g[3].Value), used, Size(g[5].Value));
                // A flash execution region normally aliases its load region. Count the load only.
                if (load) loads.Add(bank);
                else if (RamName.IsMatch(bank.Name)) ram.Add(bank);
            }
            else if (Symbol.Match(line) is { Success: true } symbol)
            {
                var g = symbol.Groups;
                string key = g[1].Value + " · " + Module(g[5].Value);
                long bytes = Size(g[4].Value, false);
                if (!g[3].Value.Equals("Data", StringComparison.OrdinalIgnoreCase))
                    map.Add(MapGroup.Functions, key, bytes);
                else if (bytes > 0)
                {
                    long start = Size(g[2].Value);
                    variables.Add(new(key, start, start + bytes - 1));
                }
            }
            else if (Section.Match(line) is { Success: true } section)
            {
                var g = section.Groups;
                long start = Size(g[1].Value), bytes = Size(g[2].Value);
                string name = g[4].Value;
                map.Add(MapGroup.Sections, name, bytes);
                map.Add(MapGroup.Modules, Module(g[5].Value), bytes);
                if (bytes > 0 && g[3].Value.Equals("RW", StringComparison.OrdinalIgnoreCase))
                    writable.Add(new(name, start, start + bytes - 1));
            }
            else return false;
            map.Format = "Keil";
            return true;
        }

        // Max=0xffffffff denotes an unbounded region. Never sum overlapping banks or infer
        // capacity from the last occupied address. Only report free RAM for a complete table.
        private static long? Capacity(List<Bank> banks, long? total)
        {
            if (banks.Count == 0 || banks.Sum(b => b.Used) != total) return null;
            long next = 0, capacity = 0;
            foreach (var bank in banks.OrderBy(b => b.Start))
            {
                if (bank.Max is 0 or >= uint.MaxValue || bank.Start < next) return null;
                next = bank.Start + bank.Max;
                capacity += bank.Max;
            }
            return capacity;
        }

        public void Finish(LinkerMap map)
        {
            map.FlashCapacity = Capacity(loads, map.Totals?.Flash);
            map.RamCapacity = Capacity(ram, map.Totals?.Ram);
            foreach (var bank in loads.Concat(ram))
                if (bank.Used > 0) map.layout.Add(new(bank.Name, bank.Start, bank.End - 1));
            if (map.RamCapacity != null && ram.All(b => b.Used <= b.Max))
            {
                map.LargestRamGap = ram.Max(b => b.Max - b.Used);
                foreach (var bank in ram.Where(b => b.Used < b.Max))
                    map.layout.Add(new(L.Text("未分配"), bank.End, bank.Start + bank.Max - 1));
            }
            map.layout.Sort((a, b) => a.First.CompareTo(b.First));

            // Both ROM constants and RAM variables are marked Data. Match by execution address,
            // excluding the stack/heap reservations and duplicate symbols for the same storage.
            writable.Sort((a, b) => a.First.CompareTo(b.First));
            int i = 0;
            long last = -1;
            foreach (var variable in variables.OrderBy(v => v.First).ThenByDescending(v => v.Bytes))
            {
                while (i < writable.Count && writable[i].Last < variable.First) i++;
                if (i == writable.Count) break;
                var section = writable[i];
                if (section.Name is "STACK" or "HEAP" || variable.First < section.First ||
                    variable.Last > section.Last || variable.First <= last) continue;
                map.Add(MapGroup.Variables, variable.Name, variable.Bytes);
                last = variable.Last;
            }
        }
    }
}
