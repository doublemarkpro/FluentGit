using FluentGit.Core;

internal static partial class Program
{
    private static async Task TemplatesAsync(string scratch)
    {
        var catalog = new ImportTemplateCatalog(Path.Combine(scratch, "template-settings"));
        foreach (var template in ImportTemplateCatalog.Defaults) template.Validate();
        Check(ImportTemplateCatalog.Defaults.Select(t => t.Name).ToHashSet().IsSupersetOf(["IAR", "Keil", "TI CCS", "STM32Cube"]),
            "built-in embedded templates");
        var team = new ImportTemplate("测试工程", "*.custom; *.key; *.hex; *.obj", "generated.c; Cache/; *.bin", "", false);
        catalog.Save(team);
        var updated = team with { Name = "团队工程" };
        catalog.Save(updated, team);
        Check(catalog.Read().Single() == updated, "persist and rename a local import template");
        await ExpectAsync<InvalidDataException>(() => Task.Run(() => catalog.Save(updated)));
        await ExpectAsync<InvalidDataException>(() => Task.Run(() => catalog.Save(team with { Include = "../bad" })));
        await ExpectAsync<InvalidDataException>(() => Task.Run(() => catalog.Save(team with { Include = "*.bin" })));
        await ExpectAsync<InvalidDataException>(() => Task.Run(() => catalog.Delete(ImportTemplateCatalog.Defaults[0])));
        Check(catalog.Read().Single() == updated, "invalid rules and protected template changes do not alter the catalog");
        catalog.Delete(updated);
        Check(catalog.Read().Count == 0, "delete custom template");
        var project = Directory.CreateDirectory(Path.Combine(scratch, "template-project")).FullName;
        Directory.CreateDirectory(Path.Combine(project, "Cache"));
        foreach (string name in new[] { "Board.ioc", "settings.custom", "Cache/test.custom", "main.c", "generated.c", "private.key", "rom.hex", "test.obj", ".gitignore" })
            File.WriteAllText(Path.Combine(project, name), "test\n");
        var scan = await ProjectImport.ScanAsync(project);
        var choices = updated.Suggest(scan);
        Check(choices.Selected.SetEquals(["Board.ioc", "main.c", "settings.custom", ".gitignore"]), "match extra files while protecting credentials, firmware, artifacts and rule files");
        var rules = scan.Rules(choices);
        Check(rules.Shared.Length == 0 && rules.Local.Contains("/generated.c") && rules.Local.Contains("/Cache/test.custom") &&
            !rules.Local.Contains("/*.c"), "template ignores are exact and local when requested");
        var selected = choices.Selected.ToHashSet();
        selected.Add("generated.c");
        Check(!scan.Rules(choices with { Selected = selected }).Local.Contains("/generated.c"), "manual choices override template suggestions");
        await scan.ValidateAsync(choices);
        var repo = await scan.CreateAsync(choices, "template test", "QA", "qa@example.invalid");
        Check(choices.Selected.SetEquals(await repo.FilesAtAsync("HEAD")) && (await repo.SnapshotAsync()).Changes.Count == 0 &&
            File.Exists(Path.Combine(project, "generated.c")), "template applies to first commit, excluded files remain untracked and intact");

        var server = Path.Combine(scratch, "sync-plan.git");
        await CliAsync(scratch, "init", "--bare", "-b", "main", server);
        var local = await GitRepository.InitAsync(Path.Combine(scratch, "sync-plan-local"));
        await CliAsync(local.Root, "remote", "add", "origin", server);
        async Task<SimpleSyncPlan> Plan() => await local.PlanSyncAsync(await local.SnapshotAsync(), "origin");
        Check((await Plan()).Advice == SyncAdvice.NoVersions, "empty sync plan");
        await CommitFileAsync(local, "shared.c", "base");
        var first = await Plan();
        Check(first.Advice == SyncAdvice.Upload && first.ToSend.Single().Path == "shared.c", "first upload lists all files");
        await local.UploadVersionsAsync(first.Review.Upload!);
        Check((await Plan()).Advice == SyncAdvice.Current, "sync plan detects matching versions");
        var peer = await GitRepository.CloneAsync(server, Path.Combine(scratch, "sync-plan-peer"));
        await CommitFileAsync(peer, "shared.c", "peer update");
        await CliAsync(peer.Root, "push", "origin", "main");
        var receive = await Plan();
        Check(receive.Advice == SyncAdvice.Receive && receive.ToReceive.Single().Status == "M" && receive.ToSend.Count == 0,
            "remote-only changes and safe receive advice");
        File.WriteAllText(Path.Combine(local.Root, "shared.c"), "unsaved");
        var dirty = await Plan();
        Check(dirty.Advice == SyncAdvice.ReviewLocal && dirty.Overlap.Single() == "shared.c" &&
            dirty.Unsaved.Count == 1 && !dirty.Review.CanReceive, "unsaved overlap blocks receive");
        await ExpectAsync<InvalidOperationException>(() => local.ReceiveVersionsAsync(receive.Review));
        await CommitFileAsync(local, "shared.c", "local update");
        await CommitFileAsync(local, "local.txt", "local only");
        var diverged = await Plan();
        Check(diverged.Advice == SyncAdvice.Integrate && diverged.ToSend.Count == 2 &&
            diverged.ToReceive.Single().Path == "shared.c" && diverged.Overlap.Single() == "shared.c" &&
            diverged.Review.Upload == null && !diverged.Review.CanReceive && !diverged.Unrelated, "divergence shows changes since the common version and prevents unsafe sync");
    }
}
