using System.Security.Cryptography;
using System.Text;

namespace FluentGit.Core;

public sealed partial class GitRepository
{
    // Caches span reopened tabs, without keeping repositories or cancellation tokens alive.
    // Cost estimates include text payloads. Giant results are returned but never retained.
    private static readonly HistoryCache<IReadOnlyList<GitCommit>> HistoryPages = new(12 * 1024 * 1024, 128);
    private static readonly HistoryCache<IReadOnlyList<FileEvent>> Timelines = new(6 * 1024 * 1024, 64);
    private static readonly HistoryCache<byte[]> ActivitySnapshots = new(12 * 1024 * 1024, 96);
    private static readonly HistoryCache<(long Added, long Deleted)> LineCounts = new(12 * 1024 * 1024, 32768);

    private sealed class HistoryCache<T>(int budget, int capacity)
    {
        private readonly LinkedList<(string Key, T Value, int Cost)> _recent = new();
        private readonly Dictionary<string, LinkedListNode<(string Key, T Value, int Cost)>> _entries = new();
        private int _cost;

        public bool TryGet(string key, out T value)
        {
            lock (_entries)
            {
                if (!_entries.TryGetValue(key, out var node)) { value = default!; return false; }
                _recent.Remove(node);
                _recent.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }

        public void Store(string key, T value, long weight)
        {
            weight += 192 + 2L * key.Length;
            if (weight > budget) return;
            lock (_entries)
            {
                if (_entries.Remove(key, out var previous))
                {
                    _recent.Remove(previous);
                    _cost -= previous.Value.Cost;
                }
                _entries[key] = _recent.AddFirst((key, value, (int)weight));
                _cost += (int)weight;
                while (_cost > budget || _entries.Count > capacity)
                {
                    var oldest = _recent.Last!.Value;
                    _entries.Remove(oldest.Key);
                    _recent.RemoveLast();
                    _cost -= oldest.Cost;
                }
            }
        }
    }

    private string HistoryContext()
    {
        static long Stamp(string directory, string name) => File.GetLastWriteTimeUtc(Path.Combine(directory, name)).Ticks;
        return $"{_gitDirectory}\0{Stamp(_commonDirectory, "config")}\0{Stamp(_commonDirectory, "shallow")}\0{Stamp(_commonDirectory, "packed-refs")}\0" +
            $"{Stamp(_commonDirectory, "info/grafts")}\0{Stamp(_commonDirectory, "info/attributes")}\0{Stamp(Root, ".gitattributes")}";
    }

    private bool HasReplacementRefs => Directory.Exists(Path.Combine(_commonDirectory, "refs", "replace")) ||
        _reftable || File.Exists(Path.Combine(_commonDirectory, "info", "grafts"));

    // Ask Git for the actual ref targets (also covers packed and symbolic refs). Reflog
    // walks and linked worktrees have extra graph roots and deliberately bypass this cache.
    private async Task<string?> GraphSnapshotAsync(CancellationToken token)
    {
        if (Directory.Exists(Path.Combine(_commonDirectory, "worktrees")) || _reftable) return null;
        var refs = await ReadAsync(["for-each-ref", "--format=%(refname)%00%(objectname)%00%(symref)"], token).ConfigureAwait(false);
        var head = await File.ReadAllTextAsync(Path.Combine(_gitDirectory, "HEAD"), token).ConfigureAwait(false);
        return HistoryContext() + '\0' + head + '\0' + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refs)));
    }
}
