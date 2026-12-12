using System.Security.Cryptography;
using FluentGit.Core;

internal static partial class Program
{
    private sealed class FirmwareCopyProbe(Action<string> inspect) : IProgress<string>
    {
        public void Report(string value) => inspect(value);
    }

    private static async Task FirmwareAsync(string scratch)
    {
        var root = Directory.CreateDirectory(Path.Combine(scratch, "firmware")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(root, "采集板"));
        await CommitFileAsync(repo, "main.c", "v1");
        var commit = await repo.ResolveCommitAsync("HEAD");
        await CliAsync(repo.Root, "tag", "-a", "firmware/v1", "-m", "v1");
        await CommitFileAsync(repo, "main.c", "v2");
        var head = await repo.ResolveCommitAsync("HEAD");
        var source = Path.Combine(repo.Root, "main.c");
        File.WriteAllText(source, "unsaved edits");
        var bin = Path.Combine(root, "主程序 1.bin");
        var map = Path.Combine(root, "debug.map");
        File.WriteAllBytes(bin, [0, 255, 9, 8, 7]);
        File.WriteAllText(map, "link map");
        var destination = Directory.CreateDirectory(Path.Combine(root, "packages")).FullName;
        Task<FirmwarePackage> Export(string tag) => repo.ExportFirmwareAsync(commit, tag, "C2000", [bin, map], destination);
        await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(head, "firmware/v1", "", [bin], destination));
        await ExpectAsync<InvalidOperationException>(() => Export("../invalid"));
        await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(commit, "v0", "", [bin], Path.Combine(repo.Root, ".git")));
        await ExpectAsync<InvalidDataException>(() => repo.ExportFirmwareAsync(commit, "v0", "", [bin, bin], destination));
        await ExpectAsync<InvalidDataException>(() => repo.ExportFirmwareAsync(commit, "v0", "", [Path.Combine(root, "manifest.json")], destination));
        await ExpectAsync<IOException>(() => repo.ExportFirmwareAsync(commit, "v0", "", [bin, Path.Combine(root, "missing.hex")], destination));
        await ExpectAsync<OperationCanceledException>(() => repo.ExportFirmwareAsync(commit, "v0", "", [bin], destination, new(true)));
        Check(!Directory.EnumerateFileSystemEntries(destination).Any(),
            "firmware rejects tag mismatches, unsafe destinations, duplicates and partial exports");

        var sourceTag = await repo.PinFirmwareSourceAsync("refs/tags/firmware/v1");
        var result = await repo.ExportFirmwareAsync(sourceTag, "firmware/v1", "C2000", [bin, map], destination);
        var dir = result.DirectoryPath;
        var data = await repo.VerifyFirmwareAsync(dir);
        string digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(bin)));
        var manifest = Path.Combine(dir, "manifest.json");
        var sums = Path.Combine(dir, "SHA256SUMS");
        Check(data.HasLocalTag && data.Manifest.TaggedAtExport && data.Manifest.Commit == commit &&
            data.Manifest.Artifacts.Length == 2 && data.Manifest.Artifacts.First().Sha256 == digest &&
            File.ReadAllLines(sums).Contains(digest + "  " + Path.GetFileName(bin)) &&
            !File.ReadAllText(manifest).Contains("firmware\\\\", StringComparison.Ordinal),
            "firmware binds an annotated tag and a non-HEAD commit to selected binary and map checksums");

        await ExpectAsync<IOException>(() => Export("firmware/v1"));
        await repo.DeleteTagAsync("firmware/v1");
        await ExpectAsync<InvalidOperationException>(() => repo.VerifyFirmwareAsync(dir));
        await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(sourceTag, "alternate", "", [bin], destination));
        await repo.CreateTagAsync("firmware/v1", commit);
        Check((await repo.VerifyFirmwareAsync(dir)).HasLocalTag,
            "firmware rejects a missing release tag and stale source tag even for an alternate version");
        var copy = Path.Combine(dir, Path.GetFileName(bin));
        File.WriteAllBytes(copy, [0, 255, 9, 8, 0]);
        await ExpectAsync<InvalidDataException>(() => repo.VerifyFirmwareAsync(dir));
        File.Copy(bin, copy, true);
        File.WriteAllText(Path.Combine(dir, "extra.tmp"), "not for release");
        await ExpectAsync<InvalidDataException>(() => repo.VerifyFirmwareAsync(dir));
        File.Delete(Path.Combine(dir, "extra.tmp"));
        var saved = File.ReadAllBytes(manifest);
        File.AppendAllText(manifest, "\n");
        await ExpectAsync<InvalidDataException>(() => repo.VerifyFirmwareAsync(dir));
        File.WriteAllBytes(manifest, saved);
        File.AppendAllText(sums, "changed");
        await ExpectAsync<InvalidDataException>(() => repo.VerifyFirmwareAsync(dir));
        Check(File.ReadAllBytes(bin).SequenceEqual(File.ReadAllBytes(copy)), "firmware detects modified bytes, metadata, checksums and extras without overwriting");

        var draft = await Export("v3-rc1");
        Check(!draft.HasLocalTag && !draft.Manifest.TaggedAtExport && !(await repo.SnapshotAsync()).Tags.Contains("v3-rc1") &&
            await repo.ResolveCommitAsync("HEAD") == head && File.ReadAllText(source) == "unsaved edits",
            "firmware draft leaves references, HEAD and worktree unchanged");
        await repo.CreateTagAsync("v3-rc1", head);
        await ExpectAsync<InvalidOperationException>(() => repo.VerifyFirmwareAsync(draft.DirectoryPath));
        await repo.DeleteTagAsync("v3-rc1");
        await repo.CreateTagAsync("v3-rc1", commit);
        Check((await repo.VerifyFirmwareAsync(draft.DirectoryPath)).HasLocalTag, "firmware rechecks the live tag against its pinned source");

        await CliAsync(repo.Root, "remote", "add", "origin", "git@github.com:example/firmware.git");
        Check((await repo.FirmwareReleasePageAsync("origin"))?.AbsoluteUri == "https://github.com/example/firmware/releases/new",
            "firmware prepares a GitHub handoff link without contacting a remote");
        await CliAsync(repo.Root, "remote", "set-url", "--push", "origin", "https://github.com/other/firmware.git");
        Check(await repo.FirmwareReleasePageAsync("origin") == null,
            "firmware hides the GitHub handoff when the push project differs from the fetch project");

        var pinned = await repo.PinFirmwareSourceAsync("HEAD");
        await repo.CreateBranchAsync("same-commit", checkout: true);
        await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(pinned, "v4", "", [bin], destination));
        await repo.CheckoutAsync("main");
        var probes = 0;
        var progress = new FirmwareCopyProbe(name =>
        {
            if (OperatingSystem.IsWindows())
            {
                // Neither later nor earlier inputs can be rewritten while the set is being exported.
                var other = name == Path.GetFileName(bin) ? map : bin;
                try
                {
                    using var writer = File.Open(other, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    throw new Exception("Another build could change an artifact during export.");
                }
                catch (IOException) { }
            }
            if (++probes == 2) CliAsync(repo.Root, "symbolic-ref", "HEAD", "refs/heads/same-commit").GetAwaiter().GetResult();
        });
        await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(pinned, "v4", "", [bin, map], destination, progress));
        Check(probes == 2 && !Directory.EnumerateDirectories(destination, "firmware-v4-*").Any() &&
            !Directory.EnumerateDirectories(destination, ".fluentgit-*").Any(),
            "firmware locks all artifacts and rechecks a branch switch at the same commit before and during export");
        await repo.CheckoutAsync("main");
        await CommitFileAsync(repo, "other.c", "v4");
        await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(pinned, "v4", "", [bin], destination));
        Check((await repo.ExportFirmwareAsync(head, "v4", "", [bin], destination)).Manifest.Commit == head,
            "firmware rejects advanced HEAD but still permits an explicit historical commit");

        var alias = Path.Combine(root, "linked");
        if (OperatingSystem.IsWindows())
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "/d", "/c", "mklink", "/J", "linked", @"采集板\.git" }) start.ArgumentList.Add(arg);
            using var make = System.Diagnostics.Process.Start(start)!;
            await make.WaitForExitAsync();
            if (make.ExitCode != 0) throw new Exception("Could not create the test junction.");
        }
        else Directory.CreateSymbolicLink(alias, Path.Combine(repo.Root, ".git"));
        try
        {
            var nested = Path.Combine(alias, "objects");
            await ExpectAsync<InvalidOperationException>(() => repo.ExportFirmwareAsync(commit, "v5", "", [bin], nested));
            Check(!Directory.EnumerateDirectories(nested, "firmware-v5-*").Any(), "firmware refuses an ancestor junction into Git metadata");
        }
        finally { Directory.Delete(alias); }
    }
}
