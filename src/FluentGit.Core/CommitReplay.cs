namespace FluentGit.Core;

public sealed record CommitReplayStep(GitCommit Commit, int Lane, IReadOnlyList<int> VisibleParents)
{
    // The history reader supplies children before parents. Reserve the first-parent lane
    // going backwards, then present the same edges in parent-before-child playback order.
    public static IReadOnlyList<CommitReplayStep> FromHistory(IReadOnlyList<GitCommit> history)
    {
        var indices = history.Select((commit, i) => (commit.Hash, Index: history.Count - i - 1))
            .ToDictionary(item => item.Hash, item => item.Index);
        var pending = new Dictionary<string, int>();
        var steps = new CommitReplayStep[history.Count];
        int FreeLane()
        {
            int lane = 0;
            while (pending.ContainsValue(lane)) lane++;
            return lane;
        }
        foreach (var commit in history)
        {
            if (!pending.Remove(commit.Hash, out int lane)) lane = FreeLane();
            var parents = new List<int>();
            for (int p = 0; p < commit.Parents.Count; p++)
            {
                string hash = commit.Parents[p];
                if (!indices.TryGetValue(hash, out int index)) continue;
                parents.Add(index);
                if (!pending.TryGetValue(hash, out int reserved))
                    pending.Add(hash, p == 0 ? lane : FreeLane());
                else if (p == 0 && lane < reserved)
                    pending[hash] = lane;
            }
            steps[indices[commit.Hash]] = new(commit, lane, parents);
        }
        return steps;
    }
}
