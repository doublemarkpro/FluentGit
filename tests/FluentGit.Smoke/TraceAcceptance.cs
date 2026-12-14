using FluentGit.Core;

internal static partial class Program
{
    private static async Task TraceAcceptanceAsync(string scratch)
    {
        const string xlink = """
            # IAR Universal Linker V6                                              #
            # Target CPU = MSP430                                                  #
            #                            -Z(DATA)DATA16_I,DATA16_Z=1C00-1          #
            #                            CFF                                       #
            #                            -Z(DATA)CSTACK+_STACK_SIZE#                #
            #                            -P(CODE)CODE=C000-FF7F,10000-1FFFF        #
            #                            -Z(CODE)INTVEC=FF80-FFFF                  #
            #                            -Z(CODE)RESET=FFFE-FFFF                   #
              PROGRAM MODULE, NAME : app
            DATA20_N
              Relative segment, address: 1C00 - 1C1F (0x20 bytes), align: 0
                       LOCAL                   ADDRESS
                       sample                  1C00
                       alias                   1C00
            <CODE> 1 (was CODE)
              Relative segment, address: C000 - C023 (0x24 bytes), align: 1
                       ENTRY                   ADDRESS       REF BY
                       loop                    C000
                       other                   C000
                 * SEGMENTS IN ADDRESS ORDER *
            DATA16_AN        0100 - 0101       2   rel  0
            DATA20_N         1C00 - 1C1F      20   rel  1
            CSTACK           1CC0 - 1CFF      40   rel  1
            <CODE> 1         C000 - C023      24   rel  1
                 1 024 bytes of CODE  memory
                    96 bytes of DATA  memory (+ 2 absolute )
                    24 bytes of CONST memory
            """;
        var map = LinkerMap.Parse("app.map", xlink);
        Check(map.Totals is { Flash: 1048, Ram: 96 } && map is { RamCapacity: 256, FlashCapacity: 81920,
            LargestRamGap: 160, StackBytes: 64 }, "XLINK wrapped linker options, non-overlapping vector capacity and free RAM");
        Check(map.Items(MapGroup.Functions).Single().Value == 36 && map.Items(MapGroup.Variables).Single().Key == "sample · app" &&
            map.Items(MapGroup.Modules)["app"] == 68 && map.Items(MapGroup.Sections).Count == 3,
            "XLINK local and exported symbols, aliases counted once, absolute registers excluded");
        var incomplete = LinkerMap.Parse("app.map", xlink.Replace("96 bytes", "100 bytes"));
        Check(incomplete.LargestRamGap == null, "inconsistent RAM table never reports spare capacity");
        var root = Directory.CreateDirectory(Path.Combine(scratch, "legacy")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "Debug", "List")).FullName;
        await File.WriteAllTextAsync(Path.Combine(root, "app.ewp"),
            "<project><configuration><name>Debug</name><state>MSP430F67791A</state><state>chip.xcl</state></configuration></project>");
        await File.WriteAllTextAsync(Path.Combine(root, "chip.xcl"), "-Z(DATA)DATA16_I=1C00-1CFF");
        await File.WriteAllTextAsync(Path.Combine(folder, "app.map"), xlink);
        await File.WriteAllTextAsync(Path.Combine(folder, "old.map"), "unknown");
        var found = await EngineeringFiles.MapsAsync(root);
        Check(found.Length == 2 && found[0] is { Device: "MSP430F67791A", Script: not null, Project: not null },
            "matching IAR configuration ranks before orphan files");
        var arm = LinkerMap.Parse("a.map", "1 bytes of readonly code memory\n2 bytes of readonly data memory\n3 bytes of readwrite data memory");
        var icf = Path.Combine(root, "arm.icf");
        await File.WriteAllTextAsync(icf, "define symbol __ICFEDIT_region_RAM_start__ = 0x2000;\ndefine symbol __ICFEDIT_region_RAM_end__ = 0x2fff;");
        arm.ReadProject(new("a.map", default, null, null, icf));
        Check(arm.RamCapacity == 4096 && arm.FlashCapacity == null, "literal ICF bounds without guessing missing regions");
        var budget = new MemoryBudget(50, 100, 85);
        await budget.SaveAsync(scratch, root);
        Check(await MemoryBudget.ReadAsync(scratch, root) == budget, "percentage warning preference is per repository");
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "trace-source"));
        await CommitFileAsync(repo, "app.c", "int sample;");
        var hash = await repo.ResolveCommitAsync("HEAD");
        await repo.CreateTagAsync("v2.1.0", hash);
        await CommitFileAsync(repo, "app.c", "int sample2;");
        string head = await repo.ResolveCommitAsync("HEAD");
        var bin = Path.Combine(folder, "app.bin");
        await File.WriteAllBytesAsync(bin, [2, 3, 4]);
        var output = Directory.CreateDirectory(Path.Combine(scratch, "releases")).FullName;
        var pkg = await repo.ExportFirmwareAsync(hash, "v2.1.0", "revA", [bin, found[0].Path], output);
        var catalog = new EngineeringCatalog(scratch);
        var entry = await catalog.ImportAsync(repo, pkg.DirectoryPath);
        Check(entry.Manifest.Origin == "manual" && entry.Manifest.Commit == hash && entry.Memory.Single().Ram == 96 &&
            await repo.ResolveCommitAsync("HEAD") == head, "trace an existing build to an older commit without changing HEAD");
        var other = Path.Combine(folder, "device_v2.1.0.hex");
        await File.WriteAllTextAsync(other, "new artifact");
        var embedded = Path.Combine(folder, "marked.bin");
        await File.WriteAllTextAsync(embedded, $"\0GIT_COMMIT={hash[..12]}\0");
        var candidates = await catalog.ScanAsync(repo, root);
        Check(candidates.Single(c => c.Files.Contains(embedded)).Commit == hash, "resolve an explicit embedded Git ID against the selected repository");
        Check(candidates.Single(c => c.Files.Contains(bin)) is { Files.Length: 2, Evidence: "SHA256" } &&
              candidates.Single(c => c.Files.Contains(other)).Commit == hash && candidates.Single(c => c.Files.Contains(found[1].Path)).Commit == null,
            "batch scan groups siblings, suggests a matching tag and digest, keeps unknown files unlinked");
        await repo.CreateTagAsync("v2.2.0", head);
        var conflict = Path.Combine(folder, "device_v2.2.0.bin");
        File.Copy(bin, conflict);
        Check((await catalog.ScanAsync(repo, root)).Single(c => c.Files.Contains(conflict)).Commit == null,
            "a conflicting tag and known digest never produce a suggested commit");
        await ExpectAsync<OperationCanceledException>(() => catalog.ScanAsync(repo, root, token: new(true)));
        var backup = await catalog.BackupAsync(repo, output);
        Check(await catalog.RestoreAsync(repo, backup) == 1 && (await catalog.EntriesAsync()).Single().Package.DirectoryPath.StartsWith(backup) &&
            File.Exists(Path.Combine(pkg.DirectoryPath, "app.bin")), "migration validates and rebinds one release without deleting its files");
        await File.AppendAllTextAsync(Directory.GetFiles(backup, "*.bin", SearchOption.AllDirectories).Single(), "x");
        var blank = new EngineeringCatalog(Path.Combine(scratch, "empty-profile"));
        await ExpectAsync<InvalidDataException>(() => blank.RestoreAsync(repo, backup));
        Check((await blank.EntriesAsync()).Count == 0, "tampered backup rejected before index updates");
    }
}
