using FluentGit.Core;

internal static partial class Program
{
    private static async Task ProductActionsAsync(string scratch)
    {
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "产品 集合")).FullName;
        var origin = await GitRepository.InitAsync(Path.Combine(folder, "upstream"));
        await CommitFileAsync(origin, "code.txt", "v1");
        var v1 = await origin.ResolveCommitAsync("HEAD");
        var local = await GitRepository.CloneAsync(origin.Root, Path.Combine(folder, "clean"));
        var dirty = await GitRepository.CloneAsync(origin.Root, Path.Combine(folder, "dirty"));
        var fork = await GitRepository.CloneAsync(origin.Root, Path.Combine(folder, "fork"));
        var missing = Path.Combine(folder, "missing");
        var draft = Path.Combine(dirty.Root, "draft.txt");
        File.WriteAllText(draft, "keep");
        await CommitFileAsync(fork, "code.txt", "local");
        var localTip = await fork.ResolveCommitAsync("HEAD");
        await CommitFileAsync(origin, "code.txt", "v2");
        var plans = await GitRepository.ReviewProductAsync([local.Root, dirty.Root, fork.Root, missing, local.Root]);
        Check(plans.Count == 4 && plans[0].Skip == null && plans.Skip(1).All(x => x.Skip != null),
            "preview filters dirty, divergent, missing and duplicate repositories");
        Check(await local.ResolveCommitAsync("HEAD") == v1 && await local.ResolveCommitAsync("origin/main") == v1,
            "preview downloads objects without updating HEAD or tracking refs");
        await CommitFileAsync(origin, "code.txt", "v3");
        var stale = await GitRepository.ApplyProductAsync([plans[0]]);
        Check(stale.Single().Kind == ProductResultKind.Skipped && await local.ResolveCommitAsync("HEAD") == v1,
            "changed remote tip invalidates approved fast-forward");
        var approved = await GitRepository.ReviewProductAsync([local.Root, dirty.Root, fork.Root]);
        var added = Path.Combine(local.Root, "new.txt");
        File.WriteAllText(added, "untracked");
        Check((await GitRepository.ApplyProductAsync([approved[0]])).Single().Kind == ProductResultKind.Skipped &&
            File.ReadAllText(added) == "untracked" && await local.ResolveCommitAsync("HEAD") == v1,
            "a new untracked file after preview protects the working tree");
        File.Delete(added);
        var done = await GitRepository.ApplyProductAsync(approved);
        var v3 = await origin.ResolveCommitAsync("HEAD");
        Check(done.Count == 3 && done[0].Kind == ProductResultKind.Applied && done.Skip(1).All(x => x.Kind == ProductResultKind.Skipped) &&
            await local.ResolveCommitAsync("HEAD") == v3 && await local.ResolveCommitAsync("origin/main") == v3 &&
            await dirty.ResolveCommitAsync("HEAD") == v1 && File.ReadAllText(draft) == "keep" &&
            await fork.ResolveCommitAsync("HEAD") == localTip, "only the clean fast-forward updates, per-repository outcomes retained");
        Check((await GitRepository.ReviewProductAsync([local.Root])).Single().Skip != null, "current branch is a no-op");
        var ignored = Path.Combine(local.Root, "build.txt");
        Directory.CreateDirectory(Path.Combine(local.Root, ".git", "info"));
        File.AppendAllText(Path.Combine(local.Root, ".git", "info", "exclude"), "\nbuild.txt\n");
        File.WriteAllText(ignored, "generated");
        await CommitFileAsync(origin, "build.txt", "new from remote");
        var blocked = await GitRepository.ApplyProductAsync(await GitRepository.ReviewProductAsync([local.Root]));
        Check(blocked.Single().Kind != ProductResultKind.Applied && await local.ResolveCommitAsync("HEAD") == v3 &&
            File.ReadAllText(ignored) == "generated" && await local.ResolveCommitAsync("origin/main") == v3,
            "failed fast-forward preserves ignored files and previous tracking ref");

        const string tag = "v2.6.0-test";
        var tags = await GitRepository.ReviewProductAsync([local.Root, origin.Root, dirty.Root, fork.Root], tag);
        Check(tags.Count(x => x.Skip == null) == 3 && !(await local.SnapshotAsync()).Tags.Contains(tag),
            "review a common version without adding tags");
        await CliAsync(origin.Root, "tag", tag, v1);
        await CommitFileAsync(fork, "code.txt", "changed after review");
        var tagged = await GitRepository.ApplyProductAsync(tags);
        Check(tagged[0].Kind == ProductResultKind.Applied && tagged.Skip(1).All(x => x.Kind == ProductResultKind.Skipped) &&
            await local.ResolveCommitAsync("refs/tags/" + tag) == v3 && await origin.ResolveCommitAsync("refs/tags/" + tag) == v1 &&
            !(await fork.SnapshotAsync()).Tags.Contains(tag), "new tags pin approved heads and preserve conflicting tags");
        Check((await GitRepository.ReviewProductAsync([local.Root], "bad..name")).Single().Skip != null,
            "invalid tags cannot be applied");
        var cancel = await GitRepository.ReviewProductAsync([origin.Root, local.Root], "do-not-create");
        Check((await GitRepository.ApplyProductAsync(cancel, new(true))).All(r => r.Kind == ProductResultKind.Canceled) &&
            !(await local.SnapshotAsync()).Tags.Contains("do-not-create"), "canceled product operation retains individual outcomes");
        await CliAsync(origin.Root, "update-index", "--add", "--cacheinfo", "160000," + v1 + ",library");
        await CliAsync(origin.Root, "commit", "-qm", "Add submodule pointer");
        var withModule = (await GitRepository.ReviewProductAsync([local.Root])).Single();
        Check(withModule.Skip != null && await local.ResolveCommitAsync("HEAD") == v3,
            "non-recursive batch update skips gitlink changes");
    }
}
