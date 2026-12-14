using System.Text;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed record FirmwareCandidate(string[] Files, string Version, string? Commit, string Evidence);

public sealed partial class EngineeringCatalog
{
    public static string Origin(FirmwareManifest manifest) => manifest.Origin switch
    {
        "build" => L.Text("自动构建"),
        "manual" => L.Text("手动关联"),
        _ => L.Text("来源待确认")
    };

    public static bool SameRepo(string a, string b) =>
        Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static readonly Regex EmbeddedId = new(@"\b(?:GIT_COMMIT|GIT_SHA|GIT_HASH)\s*[:=]\s*[""']?([a-f0-9]{7,64})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    private static async Task<string[]> ReadIdsAsync(string file, CancellationToken token)
    {
        // Only explicit ASCII markers. Raw Intel HEX characters are not firmware bytes.
        if (Path.GetExtension(file).ToLowerInvariant() is not (".bin" or ".elf" or ".out")) return [];
        await using var input = File.OpenRead(file);
        var buffer = new byte[Math.Min(input.Length, 4 * 1024 * 1024)];
        await input.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
        return EmbeddedId.Matches(Encoding.ASCII.GetString(buffer)).Select(m => m.Groups[1].Value.ToLowerInvariant())
            .Distinct().Take(4).ToArray();
    }

    public async Task<IReadOnlyList<FirmwareCandidate>> ScanAsync(GitRepository repo, string folder,
        IProgress<string>? progress = null, CancellationToken token = default)
    {
        var entries = (await EntriesAsync(token).ConfigureAwait(false)).Where(e => SameRepo(e.Root, repo.Root)).ToArray();
        var known = entries.SelectMany(e => e.Manifest.Artifacts.Select(a => (a.Sha256, e.Manifest.Commit)))
            .ToLookup(x => x.Sha256, x => x.Commit, StringComparer.OrdinalIgnoreCase);
        var tags = (await repo.SnapshotAsync(token).ConfigureAwait(false)).Tags;
        var groups = await Task.Run(() => EngineeringFiles.Walk(folder, token, skipArchives: true)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".bin" or ".hex" or ".elf" or ".out" or ".map")
            .GroupBy(f => Path.ChangeExtension(f, null), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToArray(), token).ConfigureAwait(false);
        var result = new List<FirmwareCandidate>();
        var cache = new Dictionary<string, string>();
        foreach (var g in groups)
        {
            token.ThrowIfCancellationRequested();
            var files = g.ToArray();
            progress?.Report($"{result.Count + 1}/{groups.Length}  {Path.GetFileName(g.Key)}");
            var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>();
            foreach (string file in files)
            {
                if (known.Count > 0) hashes.UnionWith(known[await FileDigestAsync(file, token).ConfigureAwait(false)]);
                ids.UnionWith(await ReadIdsAsync(file, token).ConfigureAwait(false));
            }
            string evidence = hashes.Count == 0 ? L.Text("待确认") : "SHA256";
            bool unresolved = false;
            foreach (var id in ids)
            {
                try
                {
                    string resolved = await repo.ResolveCommitAsync(id, token).ConfigureAwait(false);
                    if (!resolved.StartsWith(id, StringComparison.Ordinal)) unresolved = true;
                    else
                    {
                        hashes.Add(resolved);
                        if (evidence != "SHA256") evidence = "Git ID";
                    }
                }
                catch (GitException) { unresolved = true; }
            }
            string hint = Path.GetFileName(Path.GetDirectoryName(g.Key)) + "/" + Path.GetFileName(g.Key);
            var match = Regex.Matches(hint, @"(?<![\d.])[vV]?\d+(?:\.\d+){1,3}(?![\d.])", RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(200)).LastOrDefault();
            string version = match == null ? "" : "v" + match.Value.TrimStart('v','V');
            var matches = tags.Where(t => version.Length > 0 && t.TrimStart('V','v') == version[1..]).ToArray();
            if (matches.Length == 1)
            {
                version = matches[0];
                if (!cache.TryGetValue(version, out var hash))
                    cache[version] = hash = (await repo.PinFirmwareSourceAsync("refs/tags/" + version, token).ConfigureAwait(false)).Commit;
                hashes.Add(hash);
                if (evidence == L.Text("待确认")) evidence = "Tag";
            }
            bool conflict = hashes.Count > 1 || unresolved;
            result.Add(new(files, version, !conflict && hashes.Count == 1 ? hashes.First() : null,
                conflict ? L.Text("匹配冲突，请手动核对") : evidence));
        }
        return result;
    }

    // A backup is a portable tree of verified release directories, not a copy of machine-specific indexes.
    public async Task<string> BackupAsync(GitRepository repo, string parent, CancellationToken token = default)
    {
        var entries = (await EntriesAsync(token).ConfigureAwait(false)).Where(e => SameRepo(e.Root, repo.Root)).ToArray();
        if (entries.Length == 0) throw new InvalidOperationException(L.Text("没有可备份的固件。"));
        var full = Path.GetFullPath(parent);
        foreach (var entry in entries)
        {
            var source = Path.TrimEndingDirectorySeparator(entry.Package.DirectoryPath);
            if (SameRepo(source, full) || full.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.Text("请选择归档之外的备份位置。"));
        }
        string output = Path.Combine(full, $"FluentGit-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        var staging = Directory.CreateDirectory(output + ".partial");
        try
        {
            int index = 0;
            foreach (var entry in entries)
            {
                var package = await repo.VerifyFirmwareAsync(entry.Package.DirectoryPath, token).ConfigureAwait(false);
                var dest = staging.CreateSubdirectory($"{++index:D4}-{package.Manifest.Commit[..9]}");
                foreach (var name in package.Manifest.Artifacts.Select(f => f.Name).Append("manifest.json").Append("SHA256SUMS"))
                {
                    await using var input = File.OpenRead(Path.Combine(package.DirectoryPath, name));
                    await using var file = new FileStream(Path.Combine(dest.FullName, name), FileMode.CreateNew, FileAccess.Write);
                    await input.CopyToAsync(file, token).ConfigureAwait(false);
                }
                await repo.VerifyFirmwareAsync(dest.FullName, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(staging.FullName, output);
            return output;
        }
        finally { if (Directory.Exists(staging.FullName)) staging.Delete(true); }
    }

    public async Task<int> RestoreAsync(GitRepository repo, string root, CancellationToken token = default)
    {
        var paths = await Task.Run(() => EngineeringFiles.Walk(root, token)
            .Where(f => Path.GetFileName(f).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(Path.GetDirectoryName(f)!, "SHA256SUMS")))
            .Select(f => Path.GetDirectoryName(f)!).ToArray(), token).ConfigureAwait(false);
        if (paths.Length == 0) throw new InvalidOperationException(L.Text("找不到含校验清单的固件目录。"));
        foreach (var path in paths) await repo.VerifyFirmwareAsync(path, token).ConfigureAwait(false);
        var previous = (await EntriesAsync(token).ConfigureAwait(false)).Where(e => SameRepo(e.Root, repo.Root)).ToList();
        foreach (var path in paths)
        {
            var entry = await ImportAsync(repo, path, token).ConfigureAwait(false);
            // Rebind moved archives only. Never delete files or a different version.
            foreach (var old in previous.Where(e => e.Manifest.Commit == entry.Manifest.Commit &&
                e.Manifest.CreatedUtc == entry.Manifest.CreatedUtc && e.Manifest.Artifacts.SequenceEqual(entry.Manifest.Artifacts) &&
                !SameRepo(e.Package.DirectoryPath, path)))
                Forget(old);
            previous.Add(entry);
        }
        return paths.Length;
    }
}
