using FluentGit.Core;
using System.Security.Cryptography;
using System.Text;

internal static partial class Program
{
    private static async Task FirmwareNotesAsync(string scratch)
    {
        var root = Directory.CreateDirectory(Path.Combine(scratch, "固件说明")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(root, "board"));
        await CommitFileAsync(repo, "old.c", "baseline-only");
        await CliAsync(repo.Root, "tag", "-a", "board/v1", "-m", "first");
        var baseline = await repo.PinFirmwareSourceAsync("refs/tags/board/v1");
        await repo.CreateBranchAsync("feature", checkout: true);
        File.WriteAllText(Path.Combine(repo.Root, "采样 [A].c"), "int samples;");
        await CliAsync(repo.Root, "add", "采样 [A].c");
        await CliAsync(repo.Root, "commit", "--author=Lin <lin@example.org>", "-m", "修正 [A](url) <tag> *采样*");
        var feature = new FirmwareSource(await repo.ResolveCommitAsync("HEAD"));
        await repo.CheckoutAsync("main");
        await CliAsync(repo.Root, "mv", "old.c", "main.c");
        await repo.CommitAsync("rename entry point");
        var main = new FirmwareSource(await repo.ResolveCommitAsync("HEAD"));
        await CliAsync(repo.Root, "merge", "--no-ff", "-m", "merge sampling", "feature");
        var source = await repo.PinFirmwareSourceAsync("HEAD");
        File.WriteAllText(Path.Combine(repo.Root, "outside.txt"), "uncommitted");

        var preview = await repo.PreviewFirmwareNotesAsync(baseline, source);
        var text = preview.Markdown;
        Check(text.Contains(baseline.Commit) && text.Contains("board/v1") && text.Contains(source.Commit) &&
            text.Contains(feature.Commit[..9]) && text.Contains(main.Commit[..9]) && text.Contains("merge sampling") &&
            text.Contains("Lin") && !text.Contains("lin@example.org") && !text.Contains("baseline-only") &&
            !text.Contains("outside.txt") && !text.Contains(repo.Root, StringComparison.OrdinalIgnoreCase),
            "firmware notes list both merge parents and authors, excluding baseline and local edits");
        Check(text.Contains(@"修正 \[A\](url) \<tag\> \*采样\*") && text.Contains(@"采样 \[A\].c") &&
            text.Contains("old.c → main.c") && text.Contains("R100"),
            "firmware notes escape markup and list endpoint file changes including renames");
        await ExpectAsync<InvalidOperationException>(() => repo.PreviewFirmwareNotesAsync(feature, main));
        await ExpectAsync<InvalidOperationException>(() => repo.PreviewFirmwareNotesAsync(source, source));
        await ExpectAsync<InvalidOperationException>(() => repo.PreviewFirmwareNotesAsync(new("HEAD~1"), source));
        await ExpectAsync<InvalidOperationException>(() => repo.PreviewFirmwareNotesAsync(new(new string('0', 40)), source));
        await ExpectAsync<OperationCanceledException>(() => repo.PreviewFirmwareNotesAsync(baseline, source, new(true)));
        Check((await repo.PreviewFirmwareNotesAsync(main, source)).NotesBase == new FirmwareNotesBase(main.Commit, null),
            "firmware notes accept a pinned ancestor hash and reject equal, divergent, invalid or cancelled ranges");

        var bin = Path.Combine(root, "program.hex");
        File.WriteAllText(bin, ":00000001FF");
        var manual = Path.Combine(root, FirmwareReleaseNotes.FileName);
        File.WriteAllText(manual, "manual notes");
        var output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
        Task<FirmwarePackage> Export(string version, IProgress<string>? probe = null)
            => repo.ExportFirmwareAsync(source, version, "board", [bin], output, preview, probe, default);
        await ExpectAsync<InvalidDataException>(() =>
            repo.ExportFirmwareAsync(source, "v2", "", [bin, manual], output, preview, null, default));
        await ExpectAsync<InvalidOperationException>(() =>
            repo.ExportFirmwareAsync(main, "v2", "", [bin], output, preview, null, default));
        var previous = await repo.ExportFirmwareAsync(source, "manual", "", [bin, manual], output);
        Check((await repo.VerifyFirmwareAsync(previous.DirectoryPath)).Manifest.NotesBase == null &&
            File.ReadAllText(Path.Combine(previous.DirectoryPath, FirmwareReleaseNotes.FileName)) == "manual notes",
            "firmware preserves legacy manual notes and refuses generated name collisions or a different source");

        var path = (await Export("v2")).DirectoryPath;
        var manifest = (await repo.VerifyFirmwareAsync(path)).Manifest;
        var noteFile = Path.Combine(path, FirmwareReleaseNotes.FileName);
        var bytes = Encoding.UTF8.GetBytes(text);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Check(File.ReadAllBytes(noteFile).SequenceEqual(bytes) && manifest.NotesBase == new FirmwareNotesBase(baseline.Commit, "board/v1") &&
            manifest.Artifacts.Single(a => a.Name == FirmwareReleaseNotes.FileName).Sha256 == sha &&
            File.ReadAllLines(Path.Combine(path, "SHA256SUMS")).Contains(sha + "  " + FirmwareReleaseNotes.FileName),
            "firmware exports exact UTF-8 notes and checksums with the pinned starting tag");
        var modified = bytes.ToArray();
        modified[0] ^= 1;
        File.WriteAllBytes(noteFile, modified);
        await ExpectAsync<InvalidDataException>(() => repo.VerifyFirmwareAsync(path));
        File.WriteAllBytes(noteFile, bytes);
        var probe = new FirmwareCopyProbe(_ =>
            CliAsync(repo.Root, "tag", "--force", "board/v1", main.Commit).GetAwaiter().GetResult());
        await ExpectAsync<InvalidOperationException>(() => Export("v3", probe));
        await ExpectAsync<InvalidOperationException>(() => Export("v4"));
        await ExpectAsync<InvalidOperationException>(() => repo.VerifyFirmwareAsync(path));
        Check(Directory.EnumerateDirectories(output).Count() == 2,
            "firmware detects changed notes and moved starting tags before and during export without leaving partial files");
    }
}
