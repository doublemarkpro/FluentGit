namespace FluentGit.Core;

public static class CommitGraphFold
{
    // Walk the actual graph from every tip in topological order. A side commit remains visible
    // when another uncollapsed tip or merge still reaches it.
    public static IReadOnlyList<GitCommit> Visible(IReadOnlyList<GitCommit> history, Func<GitCommit, bool> collapsed)
    {
        var referenced = history.SelectMany(c => c.Parents).ToHashSet(StringComparer.Ordinal);
        var reachable = history.Where(c => !referenced.Contains(c.Hash)).Select(c => c.Hash).ToHashSet(StringComparer.Ordinal);
        var visible = new List<GitCommit>(history.Count);
        foreach (var commit in history)
        {
            if (!reachable.Contains(commit.Hash)) continue;
            visible.Add(commit);
            if (collapsed(commit) && commit.Parents.Count > 1) reachable.Add(commit.Parents[0]);
            else reachable.UnionWith(commit.Parents);
        }
        return visible;
    }
}
