namespace FluentGit.Core;

public sealed record BundlePreview(string Path, string Sha256, string Head, string? Branch, int Branches, int Tags);

public sealed partial class GitRepository
{
    // A portable backup contains local branches, tags and the current HEAD. Never
    // mark the bundle as a remote or copy hooks, working files or credentials.
    public async Task<BundlePreview> BackupBundleAsync(string destination, CancellationToken token = default)
    {
        var full = Path.GetFullPath(destination);
        if (!full.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) || Path.Exists(full))
            throw new InvalidOperationException(L.Text("请选择一个尚不存在的 .bundle 文件。"));
        if (full.StartsWith(Path.TrimEndingDirectorySeparator(_gitDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(Path.TrimEndingDirectorySeparator(_commonDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("请将备份保存到 Git 管理目录之外。"));
        var tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var head = await ResolveCommitAsync("HEAD", token).ConfigureAwait(false);
            var sym = await GitProcess.RunAsync(Root, ["symbolic-ref", "-q", "HEAD"], token).ConfigureAwait(false);
            // A bundle advertises HEAD's object id but does not store symbolic refs.
            // Advertise the active branch first when several branches point to HEAD.
            var args = new List<string> { "bundle", "create", tmp, "HEAD" };
            if (sym.ExitCode == 0 && sym.Output.StartsWith("refs/heads/", StringComparison.Ordinal))
                args.Add(sym.Output.TrimEnd());
            else if (sym.ExitCode != 1) sym.EnsureSuccess();
            args.AddRange(["--branches", "--tags"]);
            await ReadAsync(args, token).ConfigureAwait(false);
            var review = await InspectBundleAsync(tmp, token).ConfigureAwait(false);
            if (review.Head != head || await ResolveCommitAsync("HEAD", token).ConfigureAwait(false) != head ||
                (await GitProcess.RunAsync(Root, ["symbolic-ref", "-q", "HEAD"], token).ConfigureAwait(false)).Output != sym.Output)
                throw new InvalidOperationException(L.Text("备份期间当前版本已变化，请重试。"));
            token.ThrowIfCancellationRequested();
            File.Move(tmp, full);
            return review with { Path = full };
        }
        finally { File.Delete(tmp); }
    }

    public static async Task<BundlePreview> InspectBundleAsync(string path, CancellationToken token = default)
    {
        var full = Path.GetFullPath(path);
        await using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var hash = await FingerprintAsync(file, token).ConfigureAwait(false);
        var output = (await GitProcess.RunAsync(Path.GetDirectoryName(full)!, ["bundle", "list-heads", full], token)
            .ConfigureAwait(false)).EnsureSuccess();
        var refs = Lines(output).Select(s => s.Split(' ', 2)).Where(f => f.Length == 2).ToArray();
        var branches = refs.Where(r => r[1].StartsWith("refs/heads/", StringComparison.Ordinal)).ToArray();
        string head = refs.FirstOrDefault(r => r[1] == "HEAD")?[0] ?? branches.FirstOrDefault()?[0] ??
            throw new InvalidOperationException(L.Text("备份中没有可恢复的分支或 HEAD。"));
        var branch = branches.FirstOrDefault(r => r[0] == head)?[1]["refs/heads/".Length..];
        return new(full, hash, head, branch, branches.Length, refs.Count(r => r[1].StartsWith("refs/tags/", StringComparison.Ordinal)));
    }

    public static async Task<GitRepository> RestoreBundleAsync(BundlePreview preview, string destination,
        CancellationToken token = default)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var parent = Path.GetDirectoryName(full);
        if (parent == null || !Directory.Exists(parent) || Path.Exists(full))
            throw new InvalidOperationException(L.Text("恢复位置必须是尚不存在的新目录。"));
        await using var file = new FileStream(preview.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var now = await InspectBundleAsync(preview.Path, token).ConfigureAwait(false);
        if (now != preview) throw new InvalidOperationException(L.Text("备份文件已改变，请重新选择。"));
        string temp = Path.Combine(parent, ".fluentgit-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        bool published = false;
        try
        {
            async Task Git(params string[] args) =>
                (await GitProcess.RunAsync(temp, args, token).ConfigureAwait(false)).EnsureSuccess();
            await Git("init", "--quiet", "--object-format=" + (now.Head.Length == 64 ? "sha256" : "sha1"), ".").ConfigureAwait(false);
            await Git("bundle", "verify", now.Path).ConfigureAwait(false);
            var args = new List<string> { "-c", "fetch.fsckObjects=true", "fetch", "--no-recurse-submodules", "--no-write-fetch-head",
                "--no-tags", "--update-head-ok", "--", now.Path, "+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*" };
            if (now.Branch == null) args.Add("HEAD");
            await Git(args.ToArray()).ConfigureAwait(false);
            if (now.Branch != null) await Git("switch", "--no-guess", "--", now.Branch).ConfigureAwait(false);
            else await Git("switch", "--detach", now.Head).ConfigureAwait(false);
            var restored = await OpenAsync(temp, token).ConfigureAwait(false);
            if (await restored.ResolveCommitAsync("HEAD", token).ConfigureAwait(false) != now.Head)
                throw new InvalidDataException(L.Text("恢复后的提交与备份不匹配。"));
            token.ThrowIfCancellationRequested();
            Directory.Move(temp, full);
            published = true;
            return await OpenAsync(full, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (!published && Directory.Exists(temp))
            {
                foreach (var f in new DirectoryInfo(temp).EnumerateFiles("*", new EnumerationOptions
                    { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true }))
                    if (f.IsReadOnly) f.IsReadOnly = false;
                Directory.Delete(temp, true);
            }
        }
    }
}
