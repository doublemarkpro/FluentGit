using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FluentGit.Core;

public sealed record ProductPart(string Root, string Folder, string? Parent, string Commit, string Branch, int LocalChanges);
public sealed record ProductBaseline(string Name, DateTimeOffset Created, string Delivery, ProductPart[] Parts);
public sealed record ProductDefinition(Guid Id, string Name, string[] Roots, ProductBaseline[] Baselines, int Revision);
public sealed record ProductCommit(string Hash, string Author, string Subject);
public sealed record ProductChange(ProductPart? Before, ProductPart? After, CommitFile[] Files, ProductCommit[] Added, ProductCommit[] Removed);

// A product owns a list of independent roots. Store committed history in local bare
// repositories so cleanup, branch switches and even removal of the original checkout
// cannot invalidate an existing baseline. Git reuses objects between baselines.
public sealed partial class ProductCatalog(string profile)
{
    private readonly string location = Path.Combine(Path.GetFullPath(profile), "products-v1");
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static string Full(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    private string Metadata(Guid id) => Path.Combine(location, id.ToString("N") + ".json");
    private string Archive(string root) => Path.Combine(location, "objects",
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Full(root).ToUpperInvariant()))));
    private static InvalidDataException Invalid() => new(L.Text("产品工程数据无效，请检查本机配置。"));
    private static void CheckPart(ProductPart part)
    {
        if (part is not { Commit.Length: 40 or 64, Root: not null, Folder.Length: > 0, Branch: not null } ||
            !part.Commit.All(Uri.IsHexDigit) || !Path.IsPathFullyQualified(part.Root) ||
            part.Folder.Contains('\\') || Path.IsPathRooted(part.Folder) ||
            part.Folder.Split('/').Any(segment => segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Paths.Equals(segment, ".git") || Paths.Equals(segment, "git~1")) ||
            (part.Parent == null ? part.Folder.Contains('/') : !part.Folder.StartsWith(part.Parent + "/", StringComparison.Ordinal)))
            throw Invalid();
    }

    private static void Validate(ProductDefinition item)
    {
        if (item is not { Name.Length: > 0, Roots.Length: > 0, Baselines: not null } ||
            item.Roots.Any(root => !Path.IsPathFullyQualified(root)) || item.Roots.Distinct(Paths).Count() != item.Roots.Length)
            throw Invalid();
        foreach (var baseline in item.Baselines)
        {
            if (baseline is not { Name.Length: > 0, Delivery: not null, Parts.Length: > 0 }) throw Invalid();
            var folders = new HashSet<string>(Paths);
            var roots = new HashSet<string>(Paths);
            foreach (var part in baseline.Parts)
            {
                CheckPart(part);
                if (!folders.Add(part.Folder) || !roots.Add(part.Root) ||
                    part.Parent != null && !folders.Contains(part.Parent)) throw Invalid();
            }
        }
    }

    private async Task<ProductDefinition> LoadAsync(Guid id, CancellationToken token)
    {
        var file = new FileInfo(Metadata(id));
        if (file.Length > 32 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
        var data = JsonSerializer.Deserialize<ProductDefinition>(await File.ReadAllBytesAsync(file.FullName, token)
            .ConfigureAwait(false)) ?? throw Invalid();
        if (data.Id != id) throw Invalid();
        Validate(data);
        return data;
    }

    public async Task<ProductDefinition[]> ListAsync(CancellationToken token = default)
    {
        if (!Directory.Exists(location)) return [];
        var result = new List<ProductDefinition>();
        foreach (var path in Directory.EnumerateFiles(location, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                result.Add(await LoadAsync(id, token).ConfigureAwait(false));
        return result.OrderBy(x => x.Name, Paths).ToArray();
    }

    private async Task<ProductDefinition> StoreAsync(ProductDefinition value, CancellationToken token)
    {
        Validate(value);
        Directory.CreateDirectory(location);
        string file = Metadata(value.Id);
        using var guard = new FileStream(Path.Combine(location, "catalog.lock"), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var existing = await ListAsync(token).ConfigureAwait(false);
        if ((existing.SingleOrDefault(p => p.Id == value.Id)?.Revision ?? 0) != value.Revision)
            throw new InvalidOperationException(L.Text("产品工程已变化，请重新打开。"));
        if (existing.Any(p => p.Id != value.Id && Paths.Equals(value.Name, p.Name)))
            throw new InvalidOperationException(L.Text("产品名称已存在。"));
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var updated = value with { Revision = value.Revision + 1 };
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(updated);
            if (data.Length > 32 * 1024 * 1024) throw Invalid();
            await File.WriteAllBytesAsync(temp, data, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, file, true);
            return updated;
        }
        finally { File.Delete(temp); }
    }

    private static async Task<GitRepository> OpenRootAsync(string root, CancellationToken token)
    {
        var repo = await GitRepository.OpenAsync(root, token).ConfigureAwait(false);
        if (repo.IsBare || !Paths.Equals(Full(repo.Root), Full(root)))
            throw new InvalidOperationException(L.Format($"请选择独立的工作区根目录。{root}"));
        return repo;
    }

    public async Task<ProductDefinition> SaveAsync(ProductDefinition? original, string name, IEnumerable<string> directories,
        CancellationToken token = default)
    {
        var roots = directories.Select(Full).ToArray();
        if (roots.Length == 0 || roots.Distinct(Paths).Count() != roots.Length || string.IsNullOrWhiteSpace(name))
            throw new ArgumentException(L.Text("请填写产品名称并选择不重复的仓库。"));
        foreach (var root in roots) await OpenRootAsync(root, token).ConfigureAwait(false);
        return await StoreAsync(new(original?.Id ?? Guid.NewGuid(), name.Trim(), roots, original?.Baselines ?? [],
            original?.Revision ?? 0), token).ConfigureAwait(false);
    }

    private static async Task<string> GitAsync(string root, CancellationToken token, params string[] args) =>
        (await GitProcess.RunAsync(root, args, token).ConfigureAwait(false)).EnsureSuccess();

    private static async Task<Dictionary<string, string>> ModulesAsync(string root, string commit, CancellationToken token)
    {
        var tree = await GitAsync(root, token, "ls-tree", "-r", "-z", commit, "--").ConfigureAwait(false);
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string entry in tree.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (entry.StartsWith("160000 commit ", StringComparison.Ordinal))
            {
                int tab = entry.IndexOf('\t');
                modules.Add(entry[(tab + 1)..], entry[14..tab]);
            }
        return modules;
    }

    public async Task<ProductPart[]> InspectAsync(ProductDefinition product, CancellationToken token = default)
    {
        var parts = new List<ProductPart>();
        var seen = new HashSet<string>(Paths);
        async Task Visit(string root, string folder, string? parent, string? expected, int depth)
        {
            if (depth > 20 || !seen.Add(root))
                throw new InvalidOperationException(L.Format($"请勿重复添加子模块或嵌套过深。{root}"));
            if (expected != null && !Path.Exists(Path.Combine(root, ".git")))
                throw new InvalidOperationException(L.Format($"请先初始化子模块。{root}"));
            var repo = await OpenRootAsync(root, token).ConfigureAwait(false);
            var commit = await repo.ResolveCommitAsync("HEAD", token).ConfigureAwait(false);
            if (expected != null && expected != commit)
                throw new InvalidOperationException(L.Format($"子模块与上级仓库记录的版本不一致。{root}"));
            var branch = (await GitAsync(root, token, "branch", "--show-current").ConfigureAwait(false)).Trim();
            string status = await GitAsync(root, token, "status", "--porcelain=v1", "-z", "--no-renames").ConfigureAwait(false);
            var part = new ProductPart(root, folder, parent, commit, branch, status.Count(c => c == '\0'));
            CheckPart(part);
            parts.Add(part);
            foreach (var (child, hash) in await ModulesAsync(root, commit, token).ConfigureAwait(false))
            {
                CheckPart(part with { Folder = folder + "/" + child, Parent = folder });
                await Visit(Full(Path.Combine(root, child)), folder + "/" + child, folder, hash, depth + 1).ConfigureAwait(false);
            }
        }
        var names = new HashSet<string>(Paths);
        foreach (var root in product.Roots)
        {
            string folder = Path.GetFileName(root), chosen = folder;
            for (int i = 2; !names.Add(chosen); i++) chosen = folder + "-" + i;
            await Visit(root, chosen, null, null, 0).ConfigureAwait(false);
        }
        return parts.ToArray();
    }

    private static Task<string> InitAsync(string folder, bool bare, string sha, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        return GitAsync(folder, token, "init", "--quiet", bare ? "--bare" : "--initial-branch=main",
            "--object-format=" + (sha.Length == 64 ? "sha256" : "sha1"), ".");
    }

    private static Task<string> FetchAsync(string target, string source, string sourceRef, string destinationRef, CancellationToken token) =>
        GitAsync(target, token, "-c", "fetch.fsckObjects=true", "fetch", "--no-recurse-submodules", "--no-write-fetch-head",
            "--no-tags", "--", source, sourceRef + ":" + destinationRef);

    private static string Reference(string sha) => "refs/heads/baseline-" + sha;

    public async Task<ProductDefinition> CaptureAsync(ProductDefinition product, string name, string delivery,
        ProductPart[] preview, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(name) || product.Baselines.Any(b => Paths.Equals(b.Name, name.Trim())))
            throw new ArgumentException(L.Text("请输入未使用过的产品版本名。"));
        var parts = await InspectAsync(product, token).ConfigureAwait(false);
        if (!parts.SequenceEqual(preview)) throw new InvalidOperationException(L.Text("产品工程已变化，请重新打开。"));
        foreach (var part in parts)
        {
            string archive = Archive(part.Root);
            if (!Directory.Exists(archive) || !File.Exists(Path.Combine(archive, "HEAD")))
                await InitAsync(archive, true, part.Commit, token).ConfigureAwait(false);
            await FetchAsync(archive, part.Root, part.Commit, Reference(part.Commit), token).ConfigureAwait(false);
            await VerifyAsync(part, token).ConfigureAwait(false);
        }
        foreach (var part in parts)
            if ((await GitAsync(part.Root, token, "rev-parse", "HEAD").ConfigureAwait(false)).Trim() != part.Commit)
                throw new InvalidOperationException(L.Text("产品工程已变化，请重新打开。"));
        var baseline = new ProductBaseline(name.Trim(), DateTimeOffset.UtcNow, delivery.Trim(), parts);
        return await StoreAsync(product with { Baselines = [baseline, .. product.Baselines] }, token).ConfigureAwait(false);
    }

    private async Task<GitRepository> VerifyAsync(ProductPart part, CancellationToken token)
    {
        CheckPart(part);
        var archive = await GitRepository.OpenAsync(Archive(part.Root), token).ConfigureAwait(false);
        if (!archive.IsBare || !Paths.Equals(Full(archive.Root), Archive(part.Root)) ||
            await archive.ResolveCommitAsync(Reference(part.Commit), token).ConfigureAwait(false) != part.Commit)
            throw Invalid();
        return archive;
    }
}
