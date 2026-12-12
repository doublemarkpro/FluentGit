using FluentGit.Core;

internal static partial class Program
{
    private static async Task MemoryAnalysisAsync(string scratch)
    {
        const string gnu = """
            Discarded input sections
             .text.dead 0x00000000 0x20 bad.o
            Memory Configuration
            Name              Origin      Length      Attributes
            FLASH             0x08000000  0x00010000  xr
            RAM               0x20000000  0x00001000  rw
            Linker script and memory map
            .text             0x08000000  0x50
             .text.tick       0x08000000  0x18 app/board.o
             .text.process
                              0x08000018  0x38 app/board.o
            .data             0x20000000  0x10 load address 0x08000050
             .data.tick       0x20000000  0x10 app/board.o
            .bss              0x20000010  0x20
            """;
        var a = LinkerMap.Parse("v1.map", gnu);
        var b = LinkerMap.Parse("v2.map", gnu.Replace("0x18 app", "0x10 app").Replace(".text.process", ".text.receive"));
        Check(a.Totals is { Flash: 96, Ram: 48 } && a.Items(MapGroup.Sections)[".text"] == 80 &&
            a.Items(MapGroup.Modules)["board.o"] == 96, "GNU execution/load memory and packed object contributions");
        var changes = b.Compare(a, MapGroup.Functions).ToArray();
        Check(changes.Length == 3 && changes.Any(c => c.Name.StartsWith("tick") && c.Change == -8) &&
              changes.Any(c => c.Before == null && c.Change == 56) && changes.Any(c => c.After == null && c.Change == -56),
            "function sections include additions, removals and signed growth, excluding discarded sections");
        var keil = LinkerMap.Parse("firmware.map", """
                    convert         0x08000401   Thumb Code   44   adc.o(i.convert)
                    0x08000400 0x08000400 0x0000002c Code RO 911 i.convert adc.o
                    0x20000400 0x00000004 Data RW 920 .data adc.o
                    Total RW Size (RW Data + ZI Data)   560 (0.55kB)
                    Total ROM Size (Code + RO Data + RW Data) 16384 (16.00kB)
            """);
        Check(keil.Items(MapGroup.Functions)["convert · adc.o"] == 44 && keil.Items(MapGroup.Modules)["adc.o"] == 48 &&
            keil.Totals is { Flash: 16384, Ram: 560 }, "Keil map symbols, sections, ROM/RW totals");
        var iar = LinkerMap.Parse("app.map", """
                 .text    ro code  0x0800'00c0  0x50 main.o [1]
                 .data    inited   0x2000'0000  0x18 main.o [1]
                 inspect  0x0800'00c1 0x32 Code Gb main.o [1]
                 80 bytes of readonly code memory
                 0 bytes of readonly data memory
                 24 bytes of readwrite data memory
            """);
        Check(iar.Items(MapGroup.Functions)["inspect · main.o"] == 50 && iar.Items(MapGroup.Modules)["main.o"] == 104 &&
            iar.Totals is { Flash: 80, Ram: 24 }, "IAR hexadecimal symbols and decimal summary");
        var summary = LinkerMap.Parse("summary.map", "Program Size: Code=200 RO-data=2 RW-data=4 ZI-data=5");
        Check(!summary.Compare(keil, MapGroup.Functions).Any(), "missing table never fabricates removed functions");
        var file = Path.Combine(scratch, "firmware.map");
        await File.WriteAllTextAsync(file, gnu);
        await ExpectAsync<InvalidDataException>(() => LinkerMap.LoadAsync(file, new string('0', 64)));
        await ExpectAsync<OperationCanceledException>(() => LinkerMap.LoadAsync(file, token: new(true)));
        await File.WriteAllTextAsync(file, "unsupported text data");
        await ExpectAsync<InvalidDataException>(() => LinkerMap.LoadAsync(file));
        var limits = new MemoryBudget(95, 48);
        var profile = Path.Combine(scratch, "memory-profile");
        await limits.SaveAsync(profile, scratch);
        Check(await MemoryBudget.ReadAsync(profile, scratch) == limits && limits.OverFlash(a.Totals) && !limits.OverRam(a.Totals)
            && !(new MemoryBudget()).OverFlash(a.Totals) && !limits.OverFlash(null) &&
            await MemoryBudget.ReadAsync(profile, Path.Combine(scratch, "other")) == new MemoryBudget(),
            "project-specific budget persistence, equality, disabled and unknown measurements");
    }
}
