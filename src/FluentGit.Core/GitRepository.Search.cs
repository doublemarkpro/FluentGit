namespace FluentGit.Core;

public sealed partial class GitRepository
{
    public Task<IReadOnlySet<string>> FindPathMatchesAsync(IEnumerable<GitCommit> commits, string query,
        CancellationToken cancellationToken = default)
        => SearchChangesAsync(commits, query, false, null, cancellationToken);

    public Task<IReadOnlySet<string>> FindChangedTextAsync(IEnumerable<GitCommit> commits, string query, string? path = null,
        CancellationToken cancellationToken = default)
        => SearchChangesAsync(commits, query, true, path, cancellationToken);

    private async Task<IReadOnlySet<string>> SearchChangesAsync(IEnumerable<GitCommit> commits, string query, bool content,
        string? path, CancellationToken cancellationToken)
    {
        var matches = new HashSet<string>(StringComparer.Ordinal);
        var hashes = commits.Select(c => c.Hash).ToArray();
        if (hashes.Length == 0 || query.Length == 0) return matches;
        if (hashes.Any(hash => hash.Length is not (40 or 64) || !hash.All(Uri.IsHexDigit)))
            throw new ArgumentException(L.Text("无效的提交哈希。"), nameof(commits));

        // Git writes an empty NUL-delimited field before each header. Paths cannot contain NUL.
        // With rename detection off, both the old and the new path can match the search.
        var args = new List<string> { "diff-tree", "--stdin", "--root", "-r", "--diff-merges=first-parent",
            "--no-ext-diff", "--no-textconv", content ? "--find-renames" : "--no-renames", "--format=%x00%H", "--name-only", "-z" };
        if (content)
        {
            // -G searches changed lines rather than context or the complete file. Escape POSIX ERE metacharacters.
            var pattern = string.Concat(query.Select(c => @"\.^$|?*+()[]{}".Contains(c) ? "\\" + c : c.ToString()));
            args.Add("-i");
            args.Add("-G" + pattern);
        }
        if (path != null) args.AddRange(["--", path]);
        var output = await ReadAsync(args, cancellationToken, string.Join('\n', hashes) + "\n").ConfigureAwait(false);
        var fields = Fields(output);
        var needle = query.Replace('\\', '/');
        string? current = null;
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].Length == 0)
            {
                if (++i < fields.Length) current = fields[i];
            }
            else if (current != null && (content || fields[i].Contains(needle, StringComparison.OrdinalIgnoreCase)))
                matches.Add(current);
        }
        return matches;
    }
}
