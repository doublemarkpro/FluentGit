using System.Text;

namespace FluentGit.Core;

public sealed partial class ProductCatalog
{
    private static async Task<ProductCommit[]> CommitsAsync(GitRepository archive, string? from, string? to, CancellationToken token)
    {
        if (to == null || from == to) return [];
        string range = from == null ? to : from + ".." + to;
        string log = await GitAsync(archive.Root, token, "log", "-z", "--format=%H%x00%an%x00%s", range, "--").ConfigureAwait(false);
        string[] fields = log.Split('\0');
        var rows = new List<ProductCommit>();
        for (int i = 0; i + 2 < fields.Length; i += 3) rows.Add(new(fields[i], fields[i + 1], fields[i + 2]));
        return rows.ToArray();
    }

    public async Task<ProductChange[]> CompareAsync(ProductBaseline? from, ProductBaseline to, CancellationToken token = default)
    {
        var left = (from?.Parts ?? []).ToDictionary(p => p.Root, Paths);
        var right = to.Parts.ToDictionary(p => p.Root, Paths);
        var rows = new List<ProductChange>();
        foreach (var root in right.Keys.Union(left.Keys, Paths))
        {
            var before = left.GetValueOrDefault(root);
            var after = right.GetValueOrDefault(root);
            var archive = await VerifyAsync(after ?? before!, token).ConfigureAwait(false);
            if (before != null && after != null && before.Commit != after.Commit)
                await VerifyAsync(before, token).ConfigureAwait(false);
            CommitFile[] files;
            if (before == null || after == null)
                files = (await archive.FilesAtAsync((after ?? before!).Commit, token).ConfigureAwait(false))
                    .Select(path => new CommitFile(path, before == null ? "A" : "D", null)).ToArray();
            else if (before.Commit == after.Commit) files = [];
            else files = (await archive.CompareAsync(before.Commit, after.Commit, token).ConfigureAwait(false)).Files.ToArray();
            rows.Add(new(before, after, files,
                await CommitsAsync(archive, before?.Commit, after?.Commit, token).ConfigureAwait(false),
                await CommitsAsync(archive, after?.Commit, before?.Commit, token).ConfigureAwait(false)));
        }
        return rows.ToArray();
    }

    public static string Report(string product, ProductBaseline? from, ProductBaseline to, ProductChange[] changes)
    {
        var result = new StringBuilder().AppendLine(product + "   " + (from == null ? "" : from.Name + " → ") + to.Name);
        var authors = changes.SelectMany(c => c.Added).GroupBy(c => c.Author)
            .OrderByDescending(g => g.Count()).Select(g => g.Key + " (" + g.Count() + ")");
        result.AppendLine(to.Created.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") + "   " + to.Delivery);
        result.AppendLine(L.Format($"{changes.Length} 个仓库 · 新增 {changes.Sum(c => c.Added.Length)} 次提交 · 移出 {changes.Sum(c => c.Removed.Length)} 次提交 · {changes.Sum(c => c.Files.Length)} 个文件"));
        result.AppendLine(L.Text("提交人员") + "   " + string.Join(", ", authors));
        foreach (var item in changes)
        {
            result.AppendLine().AppendLine("━━ " + (item.After ?? item.Before!).Folder);
            result.AppendLine((item.Before?.Commit ?? "—") + " → " + (item.After?.Commit ?? "—"));
            foreach (var c in item.Added) result.AppendLine("+ " + c.Hash[..9] + "   " + c.Author + "   " + c.Subject);
            foreach (var c in item.Removed) result.AppendLine("− " + c.Hash[..9] + "   " + c.Author + "   " + c.Subject);
            foreach (var f in item.Files)
                result.AppendLine("  " + f.Status + "   " + (f.OriginalPath == null ? "" : f.OriginalPath + " → ") + f.Path);
        }
        return result.ToString();
    }

    public async Task RestoreAsync(ProductBaseline baseline, string destination, CancellationToken token = default)
    {
        string output = Full(destination);
        string? parent = Path.GetDirectoryName(output);
        if (parent == null || !Directory.Exists(parent) || Path.Exists(output))
            throw new InvalidOperationException(L.Text("恢复位置必须是尚不存在的新目录。"));
        if (baseline.Parts.Length == 0 || baseline.Parts.Any(p =>
                output.StartsWith(Full(p.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(L.Text("请选择原仓库之外的新目录。"));
        // Validate every gitlink against the stored tree before creating a single working copy.
        var pending = new Dictionary<string, (string Parent, string Hash)>(StringComparer.Ordinal);
        var folders = new HashSet<string>(Paths);
        foreach (var part in baseline.Parts)
        {
            var archive = await VerifyAsync(part, token).ConfigureAwait(false);
            if (!folders.Add(part.Folder) || part.Parent != null &&
                (!pending.Remove(part.Folder, out var link) || link != (part.Parent, part.Commit))) throw Invalid();
            foreach (var (path, hash) in await ModulesAsync(archive.Root, part.Commit, token).ConfigureAwait(false))
                pending.Add(part.Folder + "/" + path, (part.Folder, hash));
        }
        if (pending.Count > 0) throw Invalid();

        string temp = Path.Combine(parent, ".fluentgit-product-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var part in baseline.Parts)
            {
                var root = temp;
                foreach (var segment in part.Folder.Split('/'))
                {
                    root = Path.Combine(root, segment);
                    if (Path.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
                }
                if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) throw Invalid();
                await InitAsync(root, false, part.Commit, token).ConfigureAwait(false);
                await FetchAsync(root, Archive(part.Root), Reference(part.Commit), "refs/heads/product", token).ConfigureAwait(false);
                await GitAsync(root, token, "switch", "--no-guess", "product").ConfigureAwait(false);
                if ((await GitAsync(root, token, "rev-parse", "HEAD").ConfigureAwait(false)).Trim() != part.Commit)
                    throw new InvalidDataException(L.Text("恢复后的提交与备份不匹配。"));
            }
            // Nested worktrees must be populated before checking their parents.
            foreach (var part in baseline.Parts)
            {
                var root = Path.Combine(temp, part.Folder);
                if ((await GitAsync(root, token, "status", "--porcelain", "-z", "--untracked-files=normal",
                        "--ignore-submodules=none").ConfigureAwait(false)).Length != 0)
                    throw new InvalidDataException(L.Text("恢复后的文件与基线不符，已取消恢复。"));
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(temp, output);
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                foreach (var f in new DirectoryInfo(temp).EnumerateFiles("*", new EnumerationOptions
                    { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true }))
                    if (f.IsReadOnly) f.IsReadOnly = false;
                Directory.Delete(temp, true);
            }
        }
    }
}
