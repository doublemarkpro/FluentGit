using FluentGit.Core;

internal static partial class Program
{
    private static async Task ProductsAsync(string scratch)
    {
        var store = new ProductCatalog(Path.Combine(scratch, "product-profile"));
        string DirectoryFor(string folder) => Path.Combine(scratch, "product tests", folder);
        var primary = await GitRepository.InitAsync(DirectoryFor("采集仪"));
        var library = await GitRepository.InitAsync(DirectoryFor("common repo"));
        var module = await GitRepository.InitAsync(DirectoryFor("device"));
        await CommitFileAsync(primary, "main.c", "one");
        await CommitFileAsync(library, "api.h", "api");
        await CommitFileAsync(module, "device.c", "firmware");
        await CliAsync(primary.Root, "-c", "protocol.file.allow=always", "submodule", "add", module.Root, "lib/device");
        await primary.CommitAsync("device link");
        await ExpectAsync<ArgumentException>(() => store.SaveAsync(null, "duplicate", [primary.Root, primary.Root]));
        await ExpectAsync<InvalidOperationException>(() => store.SaveAsync(null, "child", [Path.Combine(primary.Root, "lib")]));
        var product = await store.SaveAsync(null, "设备", [primary.Root, library.Root]);
        var initial = await store.InspectAsync(product);
        Check(initial.Length == 3 && initial[1].Parent == initial[0].Folder && initial[1].Folder.EndsWith("lib/device"),
            "product includes main repository, independent library and recursively detected gitlink");
        product = await store.CaptureAsync(product, "v1", "first", initial);
        Check((await store.ListAsync()).Single().Baselines.Single().Parts.SequenceEqual(initial),
            "product baseline persists exact per-repository commits");
        await ExpectAsync<ArgumentException>(() => store.CaptureAsync(product, "v1", "", initial));
        await CommitFileAsync(primary, "main.c", "two");
        await ExpectAsync<InvalidOperationException>(() => store.CaptureAsync(product, "stale", "", initial));
        await CommitFileAsync(library, "api.h", "revised");
        File.WriteAllText(Path.Combine(library.Root, "local.txt"), "local");
        var preview = await store.InspectAsync(product);
        Check(preview.Last().LocalChanges == 1 && product.Baselines.Length == 1,
            "stale capture rejected and local-only changes identified");
        product = await store.CaptureAsync(product, "v2", "验收", preview);
        var newer = product.Baselines[0];
        var older = product.Baselines[1];
        var diff = await store.CompareAsync(older, newer);
        Check(diff.Length == 3 && diff[1].Files.Length == 0 && diff.Sum(c => c.Added.Length) == 2 &&
            diff.SelectMany(c => c.Files).All(f => f.Status == "M") && diff.Sum(c => c.Files.Length) == 2,
            "product comparison includes unchanged submodule and changes from both repositories");
        string report = ProductCatalog.Report(product.Name, older, newer, diff);
        Check(report.Contains("验收") && report.Contains("main.c") && report.Contains("api.h") &&
            report.Contains(diff[0].Added.Single().Author), "delivery report includes subjects, authors, files and notes");
        Check((await store.CompareAsync(newer, older)).Sum(c => c.Removed.Length) == 2,
            "reverse comparison distinguishes removed commits");
        var current = await store.SaveAsync(product, product.Name, [primary.Root]);
        await ExpectAsync<InvalidOperationException>(() => store.SaveAsync(product, product.Name, [library.Root]));
        current = await store.CaptureAsync(current, "v3", "", await store.InspectAsync(current));
        Check((await store.CompareAsync(newer, current.Baselines[0])).Single(c => c.After == null).Files.Single().Status == "D",
            "changing product membership preserves previous baselines and reports removed repositories");
        string target = DirectoryFor("destination");
        await ExpectAsync<InvalidDataException>(() => store.RestoreAsync(older with { Parts = [.. older.Parts.Where(p => p.Parent == null)] }, target));
        await ExpectAsync<InvalidDataException>(() => store.RestoreAsync(older with
            { Parts = [older.Parts[0] with { Folder = "../outside" }] }, target));
        await ExpectAsync<InvalidOperationException>(() => store.RestoreAsync(older, library.Root));
        await ExpectAsync<OperationCanceledException>(() => store.RestoreAsync(older, target, new CancellationToken(true)));
        Check(!Directory.Exists(target), "missing submodule, unsafe destination and cancellation cannot publish a partial product");
        Directory.Move(primary.Root, DirectoryFor("moved main"));
        Directory.Move(library.Root, DirectoryFor("moved library"));
        await store.RestoreAsync(newer, target);
        foreach (var item in newer.Parts)
        {
            var copy = await GitRepository.OpenAsync(Path.Combine(target, item.Folder));
            Check(await copy.ResolveCommitAsync("HEAD") == item.Commit && (await copy.SnapshotAsync()).Changes.Count == 0,
                "restoration without original checkout produces clean exact commit for " + item.Folder);
        }
        Check(!File.Exists(Path.Combine(target, newer.Parts.Last().Folder, "local.txt")) &&
            File.ReadAllText(Path.Combine(DirectoryFor("moved library"), "local.txt")) == "local",
            "restoration excludes unsaved files and leaves original work intact");
    }
}
