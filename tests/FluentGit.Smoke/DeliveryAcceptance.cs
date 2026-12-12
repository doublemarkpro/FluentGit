using System.IO.Compression;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task DeliveryAsync(string scratch)
    {
        var profile = Directory.CreateDirectory(Path.Combine(scratch, "customer-history")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "device-source"));
        await CommitFileAsync(repo, "main.c", "int main() { return 0; }");
        var source = await repo.PinFirmwareSourceAsync("HEAD");
        var file = Path.Combine(scratch, "设备.bin");
        await File.WriteAllBytesAsync(file, [0, 1, 2, 3, 255]);
        var output = Directory.CreateDirectory(Path.Combine(scratch, "shipments")).FullName;
        var package = await repo.ExportFirmwareAsync(source, "v1.2.0", "Board A", [file], output);
        var entry = await new EngineeringCatalog(profile).ImportAsync(repo, package.DirectoryPath);
        var store = new DeliveryCatalog(profile);
        var input = new DeliveryInput("PrivateCustomer", "Board A", new(2026, 12, 13), "更新采样周期", "InternalOnly");
        var build = new MatrixBuildRecord(repo.Root, source.Commit, input.Device, "Release", "tool.exe", "2.0",
            new string('a', 64), ["PrivateArg"], "Windows", DateTimeOffset.UtcNow, 300, 0, true, package.DirectoryPath, "v1.2.0");
        await ExpectAsync<InvalidOperationException>(() => store.CreateAsync(entry, input, build with { Version = "other" }, output));
        await ExpectAsync<InvalidOperationException>(() => store.CreateAsync(entry, input, null, package.DirectoryPath));
        Check((await store.HistoryAsync()).Length == 0, "mismatched build and in-place output rejected before delivery");
        var saved = await store.CreateAsync(entry, input, build, output);
        var reread = (await new DeliveryCatalog(profile).HistoryAsync()).Single();
        Check(reread.Input == input && reread.Commit == source.Commit && reread.Build != null &&
            await DeliveryCatalog.VerifyDeliveryAsync(reread), "delivery history retains customer, date, model, build, commit and ZIP checksum");
        var zipPath = Path.Combine(saved.Folder, "firmware.zip");
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            string Text(string name) { using var reader = new StreamReader(zip.GetEntry(name)!.Open()); return reader.ReadToEnd(); }
            var json = Text("delivery.json");
            Check(!json.Contains("Private") && !json.Contains("InternalOnly") && !json.Contains(Path.GetFileName(scratch)) && json.Contains("device-source") &&
                json.Contains(source.Commit) && json.Contains("tool.exe"), "customer notes, paths and arguments excluded from delivery metadata");
            Check(Text("SHA256SUMS").Contains(entry.Manifest.Artifacts[0].Sha256) && Text("RELEASE_NOTES.md") == input.Notes &&
                zip.GetEntry("artifacts/设备.bin")!.Length == 5, "delivery includes reviewed artifacts, checksums and UTF-8 notes");
        }
        await File.AppendAllTextAsync(zipPath, "broken");
        Check(!await DeliveryCatalog.VerifyDeliveryAsync(saved), "detect modified delivery ZIP");
        await File.AppendAllTextAsync(Path.Combine(package.DirectoryPath, "设备.bin"), "broken");
        await ExpectAsync<InvalidDataException>(() => store.CreateAsync(entry, input, build, output));
        Check((await store.HistoryAsync()).Length == 1 && !Directory.EnumerateDirectories(output, ".delivery-*").Any(),
            "tampered firmware cannot create a new customer record or partial output");
    }
}
