using System.IO.Compression;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task EngineeringAsync(string scratch)
    {
        var suite = Directory.CreateDirectory(Path.Combine(scratch, "embedded-projects")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(suite, "测试板"));
        var output = Directory.CreateDirectory(Path.Combine(suite, "发布 包")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(repo.Root, "build")).FullName;
        var file = Path.Combine(repo.Root, "source.c");
        await CommitFileAsync(repo, ".gitignore", "build/");
        await CommitFileAsync(repo, "source.c", "int setup;");
        await CommitFileAsync(repo, "detail.h", "#pragma once");
        var head = await repo.PinFirmwareSourceAsync("HEAD");
        var baseline = await repo.ResolveCommitAsync("HEAD~1");
        await repo.CreateTagAsync("v1.0.0");
        await File.WriteAllTextAsync(file, "int dirty;");
        var zip = await repo.ExportSourceZipAsync(head, output, ["**/*.h", ".gitignore"]);
        using (var archive = ZipFile.OpenRead(zip.FilePath))
        using (var reader = new StreamReader(archive.Entries.Single().Open()))
            Check(archive.Entries.Single().FullName == "source.c" && (await reader.ReadToEndAsync()).Trim() == "int setup;" &&
                await EngineeringCatalog.FileDigestAsync(zip.FilePath) == zip.Sha256, "source ZIP uses pinned commits, exclusions and original committed bytes");
        await ExpectAsync<IOException>(() => repo.ExportSourceZipAsync(head, output, []));
        await ExpectAsync<ArgumentException>(() => repo.ExportSourceZipAsync(new(baseline), output, ["../bad"]));
        await ExpectAsync<InvalidOperationException>(() => repo.ExportSourceZipAsync(head, Path.Combine(repo.Root, ".git"), []));
        var old = await repo.ExportSourceZipAsync(new(baseline), output, []);
        Check(old.FileCount == 2 && !Directory.EnumerateFiles(output, "*.tmp").Any(), "historical ZIP, safe destinations and existing output preservation");

        var map = Path.Combine(logs, "board.map");
        var binary = Path.Combine(logs, "kernel.bin");
        await File.WriteAllBytesAsync(binary, [1, 0, 5]);
        await File.WriteAllTextAsync(map, "Program Size: Code=123 RO-data=32 RW-data=8 ZI-data=43\n");
        var preflight = await repo.CheckEngineeringReleaseAsync(head, "v1.0.0", [map, binary], output, false);
        Check(preflight is { MatchesHead: true, LocalChanges: 1, TagExists: true } && preflight.Bytes > 3,
            "firmware preflight checks tag, working changes, commit and input size");
        await ExpectAsync<InvalidDataException>(() => repo.CheckEngineeringReleaseAsync(head, "v1.0.0", [map, map], output, false));
        await ExpectAsync<InvalidOperationException>(() => repo.CheckEngineeringReleaseAsync(new(baseline), "v1.0.0", [map], output, false));
        var catalog = new EngineeringCatalog(Path.Combine(suite, "profile"));
        var release = await repo.ExportFirmwareAsync(head, "v1.0.0", "Board A", [binary, map], output);
        var first = await catalog.ImportAsync(repo, release.DirectoryPath);
        await catalog.ImportAsync(repo, release.DirectoryPath);
        var cached = (await catalog.EntriesAsync()).Single();
        var sha = await EngineeringCatalog.FileDigestAsync(binary);
        Check(cached.Matches("board a") && cached.Matches("kernel.bin") && cached.MatchesSha(sha).Single() == "kernel.bin" &&
            cached.Manifest.Commit == head.Commit && cached.Memory.Single() is { Flash: 163, Ram: 51 },
            "local firmware catalog persists verified target, digest lookup and Keil memory totals without duplicates");
        Check(EngineeringMemory.Parse("iar.map", "  3 456 bytes of readonly  code memory\n  54 bytes of readonly  data memory\n   15 bytes of readwrite data memory") is { Flash: 3510, Ram: 15 } &&
            EngineeringMemory.Parse("gnu.map", "  FLASH: 4 KB  32 KB 12%\nRAM: 12 B 4 KB 0.1%") is { Flash: 4096, Ram: 12 } &&
            EngineeringMemory.Parse("unknown.map", "Code=2") == null, "recognized IAR and GNU summaries, unknown format has no fabricated usage");
        await File.WriteAllTextAsync(map, "Program Size: Code=125 RO-data=32 RW-data=8 ZI-data=43");
        var newer = await repo.ExportFirmwareAsync(head, "v1.1.0", "Board A", [map], output);
        var second = await catalog.ImportAsync(repo, newer.DirectoryPath);
        var trend = second.Trend(await catalog.EntriesAsync(), second.Memory.Single()).ToArray();
        Check(trend.Length == 2 && trend[0].Usage.Flash - trend[1].Usage.Flash == 2,
            "memory history groups by repository, model, map file and linker format");
        await File.WriteAllTextAsync(Path.Combine(newer.DirectoryPath, "board.map"), "modified");
        await ExpectAsync<InvalidDataException>(() => catalog.ImportAsync(repo, newer.DirectoryPath));
        catalog.Forget(second);
        Check((await catalog.EntriesAsync()).Single().Manifest.Version == first.Manifest.Version && Directory.Exists(newer.DirectoryPath),
            "tampered firmware is rejected and removing a catalog entry leaves files in place");

        if (!OperatingSystem.IsWindows()) return;
        var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, "git.exe")).First(File.Exists);
        // A local Git archive is the test compiler. No vendor tools, network or project scripts are invoked.
        var plan = new EngineeringBuildPlan("Git", git, ["archive", "--format=tar", "--output=build/device image.bin", "HEAD"],
            ["build/device image.bin"], output, "Board A");
        await ExpectAsync<InvalidOperationException>(() => repo.BuildProjectAsync(plan, "v2.0.0"));
        await File.WriteAllTextAsync(file, "int setup;\n");
        var built = await repo.BuildProjectAsync(plan, "v2.0.0");
        Check(built.Command.ExitCode == 0 && built.Package?.Manifest is { Target: "Board A", Version: "v2.0.0" }
            && built.Package.Manifest.Commit == head.Commit && built.Package.Manifest.Artifacts.Single().Name == "device image.bin",
            "build-and-archive passes arguments literally, rejects dirty sources and pins HEAD");
        var stale = await repo.BuildProjectAsync(plan with { Arguments = ["status", "--short"] }, "v2.1.0");
        var failure = await repo.BuildProjectAsync(plan with { Arguments = ["rev-parse", "--verify", "missing-revision"] }, "v2.1.0");
        Check(stale.ArchiveError != null && stale.Package == null && failure.Command.ExitCode != 0 && failure.Package == null &&
            !Directory.EnumerateDirectories(output, "firmware-v2.1.0-*").Any(), "stale outputs and failed commands never get archived");
        await ExpectAsync<OperationCanceledException>(() => repo.BuildProjectAsync(plan, null, new(true)));
        await ExpectAsync<ArgumentException>(() => repo.BuildProjectAsync(plan with { Executable = Path.Combine(repo.Root, "script.exe") }));
        await ExpectAsync<ArgumentException>(() => repo.BuildProjectAsync(plan with { Outputs = ["../outside.bin"] }, "v2.1.0"));
        Check(await repo.ResolveCommitAsync("HEAD") == head.Commit && (await repo.SnapshotAsync()).Changes.Count == 0,
            "engineering rejects project-supplied executables and path escapes, leaves Git clean");
    }
}
