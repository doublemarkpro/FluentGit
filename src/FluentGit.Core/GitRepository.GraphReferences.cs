namespace FluentGit.Core;

public sealed partial class GitRepository
{
    private const string GraphHiddenRefKey = "fluentgit.hiddenRef";
    private string GraphFilterFile => Path.Combine(_gitDirectory, "fluentgit-graph-filters");

    public async Task<IReadOnlySet<string>> HiddenGraphRefsAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(GraphFilterFile)) return new HashSet<string>(StringComparer.Ordinal);
        var result = await GitProcess.RunAsync(Root, ["config", "--file", GraphFilterFile, "--null", "--get-all", GraphHiddenRefKey], token).ConfigureAwait(false);
        return result.ExitCode == 1 ? new HashSet<string>(StringComparer.Ordinal) :
            Fields(result.EnsureSuccess()).ToHashSet(StringComparer.Ordinal);
    }

    public Task SetGraphVisibilityAsync(IReadOnlyDictionary<string, bool> visibility, CancellationToken token = default) =>
        WriteAsync(async () =>
        {
            foreach (var (name, visible) in visibility)
            {
                if (!(name.StartsWith("refs/heads/", StringComparison.Ordinal) || name.StartsWith("refs/remotes/", StringComparison.Ordinal) ||
                    name.StartsWith("refs/tags/", StringComparison.Ordinal)) || name.Contains('\0') || name.Contains('\n'))
                    throw new ArgumentException(L.Text("无效的图表引用名称。"), nameof(visibility));
                // Store independent multivars: changing one ref never overwrites an unrelated preference.
                string[] command = visible ? ["config", "--file", GraphFilterFile, "--fixed-value", "--unset-all", GraphHiddenRefKey, name] :
                    ["config", "--file", GraphFilterFile, "--fixed-value", "--replace-all", GraphHiddenRefKey, name, name];
                var result = await GitProcess.RunAsync(Root, command, token).ConfigureAwait(false);
                if (!(visible && result.ExitCode == 5)) result.EnsureSuccess();
            }
        }, token, allowBare: true);

    public static bool IsGraphRefHidden(string fullRef, IReadOnlySet<string> rules)
    {
        if (rules.Contains(fullRef)) return true;
        if (!fullRef.StartsWith("refs/remotes/", StringComparison.Ordinal)) return false;
        for (var slash = fullRef.IndexOf('/', "refs/remotes/".Length); slash >= 0; slash = fullRef.IndexOf('/', slash + 1))
            if (rules.Contains(fullRef[..(slash + 1)])) return true;
        return false;
    }

    public async Task<IReadOnlyList<string>> GraphFilterChoicesAsync(CancellationToken token = default)
    {
        var refs = ReadAsync(["for-each-ref", "--format=%(refname)%00%(symref)", "refs/heads", "refs/remotes", "refs/tags"], token);
        var remotes = ReadAsync(["remote"], token);
        await Task.WhenAll(refs, remotes).ConfigureAwait(false);
        return Lines(refs.Result).Select(s => s.Split('\0')).Where(a => a[1].Length == 0).Select(a => a[0])
            .Concat(Lines(remotes.Result).Select(r => "refs/remotes/" + r + "/")).Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<(HashSet<string> Heads, Dictionary<string, string> Aliases)> FilterGraphRootsAsync(
        IReadOnlySet<string> hidden, bool tags, bool reflog, CancellationToken token)
    {
        var refsTask = ReadAsync(["for-each-ref", "--format=%(refname)%00%(objectname)%00%(symref)"], token);
        var treesTask = WorktreesAsync(token);
        await Task.WhenAll(refsTask, treesTask).ConfigureAwait(false);
        var heads = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var logs = new List<string>();
        foreach (var line in Lines(refsTask.Result))
        {
            var parts = line.Split('\0');
            var name = parts[0];
            if (parts[2].Length > 0) { aliases[name] = parts[2]; continue; }
            if (name == "refs/stash" || !tags && name.StartsWith("refs/tags/", StringComparison.Ordinal) || IsGraphRefHidden(name, hidden)) continue;
            heads.Add(parts[1]);
            logs.Add(name);
        }
        // A symbolic HEAD is already represented by its branch. Adding it again would resurrect a hidden active branch.
        foreach (var tree in treesTask.Result.Where(t => t.Branch == null && !t.Bare && !t.Prunable && t.Head.Length > 0))
        {
            heads.Add(tree.Head);
            if (tree.Current) logs.Add("HEAD");
        }
        if (reflog && logs.Count > 0)
        {
            var extra = await ReadAsync(["log", "-g", "--format=%H", "--stdin"], token, string.Join('\n', logs) + "\n").ConfigureAwait(false);
            heads.UnionWith(Lines(extra));
        }
        return (heads, aliases);
    }

    private static string VisibleDecorations(string decorations, IReadOnlySet<string> hidden, IReadOnlyDictionary<string, string>? aliases)
    {
        var visible = new List<string>();
        foreach (var label in decorations.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            var name = label.StartsWith("HEAD -> ", StringComparison.Ordinal) ? label[8..] :
                label.StartsWith("tag: ", StringComparison.Ordinal) ? label[5..] : label;
            if (IsGraphRefHidden(name, hidden) || aliases?.TryGetValue(name, out var target) == true && IsGraphRefHidden(target, hidden)) continue;
            var shortName = name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name[11..] :
                name.StartsWith("refs/remotes/", StringComparison.Ordinal) ? name[13..] :
                name.StartsWith("refs/tags/", StringComparison.Ordinal) ? name[10..] : name;
            visible.Add(label[..(label.Length - name.Length)] + shortName);
        }
        return string.Join(", ", visible);
    }
}
