using FluentGit;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task Workspace23Async(string scratch)
    {
        var repo = await GitRepository.InitAsync(Path.Combine(scratch, "bundle source"));
        await CommitFileAsync(repo, "版本.txt", "initial");
        await CliAsync(repo.Root, "branch", "feature");
        await CliAsync(repo.Root, "tag", "vTest");
        await CommitFileAsync(repo, "版本.txt", "current");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "版本.txt"), "private");
        var backup = await repo.BackupBundleAsync(Path.Combine(scratch, "离线.bundle"));
        Check(backup.Branches == 2 && backup.Tags == 1 && backup.Branch == "main" && backup.Sha256.Length == 64, "bundle preview includes branches, tags and HEAD");
        await ExpectAsync<InvalidOperationException>(() => repo.BackupBundleAsync(backup.Path));
        await ExpectAsync<InvalidOperationException>(() => GitRepository.RestoreBundleAsync(backup, repo.Root));
        var restored = await GitRepository.RestoreBundleAsync(backup, Path.Combine(scratch, "恢复工程"));
        Check((await File.ReadAllTextAsync(Path.Combine(restored.Root, "版本.txt"))).Trim() == "current" &&
            (await restored.HistoryAsync("feature")).Count == 1 && (await restored.HistoryAsync("vTest")).Count == 1, "offline restore checks out committed files only");
        await CliAsync(repo.Root, "branch", "alpha");
        var sharedTip = await repo.BackupBundleAsync(Path.Combine(scratch, "same-tip.bundle"));
        Check(sharedTip.Branch == "main" && sharedTip.Branches == 3, "active branch wins when multiple branches share HEAD");
        await CliAsync(repo.Root, "switch", "--detach", "main");
        await CommitFileAsync(repo, "other", "detached");
        var isolated = await repo.BackupBundleAsync(Path.Combine(scratch, "detached.bundle"));
        var copy = await GitRepository.RestoreBundleAsync(isolated, Path.Combine(scratch, "detached copy"));
        Check(isolated.Branch == null && File.Exists(Path.Combine(copy.Root, "other")), "offline restore retains a detached tip");
        await File.AppendAllTextAsync(backup.Path, "tamper");
        var rejected = Path.Combine(scratch, "rejected");
        await ExpectAsync<InvalidOperationException>(() => GitRepository.RestoreBundleAsync(backup, rejected));
        Check(!Path.Exists(rejected), "bundle changed after preview leaves no destination");

        await CliAsync(repo.Root, "remote", "add", "origin", restored.Root);
        var allowed = (await GitRepository.ReviewBatchFetchAsync([repo.Root])).Single();
        await CliAsync(repo.Root, "remote", "set-url", "origin", copy.Root);
        var changed = (await GitRepository.ReviewBatchFetchAsync([repo.Root])).Single();
        Check(allowed.AddressHash.Length == 64 && allowed.AddressHash != changed.AddressHash, "scheduled fetch pin changes when remote changes");

        var profile = new ClientSettings { Theme = "深色", Language = "en-US", FetchMinutes = 15 };
        profile.FetchSubscriptions.Add(new(repo.Root, "origin", "sensitive"));
        profile.FavoriteProjects.Add(repo.Root);
        profile.Shortcuts["Ctrl+T"] = "Ctrl+K";
        profile.CommitTemplates.Add("fix", "fix: example\n\nNotes");
        profile.ActivityRepositories.Add(repo.Root, new("alias", true, 2, "#12ABCD", "Firmware"));
        var path = Path.Combine(scratch, "导出.json");
        await profile.ExportProfileAsync(path);
        var imported = await ClientSettings.ReadProfileAsync(path);
        Check(imported.Theme == profile.Theme && imported.Language == profile.Language &&
            imported.FavoriteProjects.Contains(repo.Root.ToUpperInvariant()) && imported.Shortcuts["Ctrl+T"] == "Ctrl+K" &&
            imported.CommitTemplates["fix"].EndsWith("Notes") && imported.ActivityRepositories[repo.Root].Group == "Firmware",
            "configuration backup preserves user preferences and groups");
        Check(imported.FetchSubscriptions.Count == 0 && imported.FetchMinutes == 0 &&
            !(await File.ReadAllTextAsync(path)).Contains("sensitive"), "import cannot enable scheduled tasks");
        await File.WriteAllTextAsync(path, "{}");
        await ExpectAsync<InvalidDataException>(() => ClientSettings.ReadProfileAsync(path));
    }
}
