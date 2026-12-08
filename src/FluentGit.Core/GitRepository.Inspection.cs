using System.Diagnostics;
using System.Globalization;

namespace FluentGit.Core;

public sealed record BlobSize(string Path, long Bytes);
public sealed record Timing(string Operation, TimeSpan Elapsed);
public sealed record SubmoduleLink(string Name, string Path, bool Initialized);

public sealed partial class GitRepository
{
    private static readonly Dictionary<string, string> IgnorePatterns = new()
    {
        [".NET / WinUI"] = "**/bin/\n**/obj/\n.vs/\n*.user\n*.suo\n",
        ["C / C++"] = "build/\nout/\n.vs/\n*.obj\n*.o\n*.pdb\n",
        ["Node.js"] = "node_modules/\ndist/\ncoverage/\n.env\n",
        ["Python"] = "__pycache__/\n*.py[cod]\n.venv/\n.pytest_cache/\n"
    };
    public static IReadOnlyList<string> IgnoreTemplates { get; } = [L.Text("不添加"), .. IgnorePatterns.Keys];
    public async Task<string?> SuperprojectAsync(CancellationToken token = default)
    {
        if (IsBare) return null;
        var parent = (await ReadAsync(["rev-parse", "--show-superproject-working-tree"], token).ConfigureAwait(false)).TrimEnd('\r', '\n');
        return parent.Length == 0 ? null : Path.GetFullPath(parent);
    }
    public async Task<IReadOnlyList<SubmoduleLink>> SubmoduleLinksAsync(CancellationToken token = default)
    {
        if (IsBare || !File.Exists(Path.Combine(Root, ".gitmodules"))) return [];
        var config = await GitProcess.RunAsync(Root, ["config", "--file", ".gitmodules", "--null", "--get-regexp", "^submodule\\..*\\.path$"], token).ConfigureAwait(false);
        if (config.ExitCode == 1) return [];
        var links = new List<SubmoduleLink>();
        foreach (var field in Fields(config.EnsureSuccess()))
        {
            int split = field.IndexOf('\n');
            if (split < 0) continue;
            var name = field[(split + 1)..];
            if (name.Length == 0 || Path.IsPathRooted(name) || name.Replace('\\', '/').Split('/').Any(p => p is "." or ".." or "")) continue;
            var path = Path.GetFullPath(name, Root);
            var git = Path.Combine(path, ".git");
            links.Add(new(name, path, File.Exists(git) || Directory.Exists(git)));
        }
        return links;
    }
    public async Task<IReadOnlyList<string>> IgnoredPathsAsync(CancellationToken token = default)
        => Fields(await ReadAsync(["ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z"], token).ConfigureAwait(false));
    public async Task<bool> CreateIgnoreFileAsync(string template, CancellationToken token = default)
    {
        RequireWorkingTree();
        if (!IgnorePatterns.TryGetValue(template, out var contents)) throw new ArgumentException(L.Text("未知模板。"), nameof(template));
        string path = Path.Combine(Root, ".gitignore");
        string temporary = Path.Combine(Root, ".fluentgit-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, contents, token).ConfigureAwait(false);
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { return false; }
            return true;
        }
        finally { File.Delete(temporary); }
    }
    public Task AnnotateTagAsync(string name, string message, CancellationToken token = default)
        => CommandAsync(["tag", "-a", "-F", "-", RefArgument(name), "HEAD"], token, message);

    public async Task<IReadOnlyList<BlobSize>> BlobSizesAsync(string revision = "HEAD", CancellationToken token = default)
    {
        var rows = Fields(await ReadAsync(["ls-tree", "-r", "-l", "-z", RefArgument(revision)], token).ConfigureAwait(false));
        var sizes = new List<BlobSize>();
        foreach (string row in rows)
        {
            int tab = row.IndexOf('\t');
            if (tab < 0) continue;
            var header = row[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header.Length == 4 && header[1] == "blob" && long.TryParse(header[3], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
                sizes.Add(new(row[(tab + 1)..], size));
        }
        return sizes;
    }

    public async Task<IReadOnlyList<Timing>> BenchmarkAsync(CancellationToken token = default)
    {
        var results = new List<Timing>();
        async Task Time(string label, string[] args)
        {
            var watch = Stopwatch.StartNew();
            await ReadAsync(args, token).ConfigureAwait(false); results.Add(new(label, watch.Elapsed));
        }
        await Time(L.Text("列出引用"), ["for-each-ref", "--format=%(objectname)"]);
        await Time(L.Text("遍历最近 1,000 个提交"), ["rev-list", "--all", "--max-count=1000"]);
        await Time(L.Text("统计对象库"), ["count-objects", "-v"]);
        return results;
    }

    public Task<string> SigningKeyAsync(CancellationToken token = default) => ConfigAsync("user.signingkey", token);
    public Task<string> SshCommandAsync(CancellationToken token = default) => ConfigAsync("core.sshCommand", token);
    public Task SetSigningKeyAsync(string key, CancellationToken token = default) => SetOrUnsetLocalAsync("user.signingkey", key, token);
    public Task SetSshIdentityAsync(string? path, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return SetOrUnsetLocalAsync("core.sshCommand", "", token);
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new ArgumentException(L.Text("请选择现有 SSH 密钥文件。"));
        // Git evaluates core.sshCommand using its shell. Quote the entire local filename as one argument.
        var quoted = "'" + path.Replace('\\', '/').Replace("'", "'\"'\"'") + "'";
        return SetOrUnsetLocalAsync("core.sshCommand", "ssh -o IdentitiesOnly=yes -i " + quoted, token);
    }
    private Task SetOrUnsetLocalAsync(string key, string value, CancellationToken token) => WriteAsync(async () =>
    {
        if (value.Length != 0) { await ReadAsync(["config", "--local", key, value], token).ConfigureAwait(false); return; }
        var remove = await GitProcess.RunAsync(Root, ["config", "--local", "--unset-all", key], token).ConfigureAwait(false);
        if (remove.ExitCode != 5) remove.EnsureSuccess();
    }, token, allowBare: true);
}
