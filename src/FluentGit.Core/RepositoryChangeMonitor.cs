namespace FluentGit.Core;

public readonly record struct RepositoryVersion(long Worktree, long References);

/// <summary>Tracks invalidation only. The UI decides when to read Git again.</summary>
public sealed class RepositoryChangeMonitor : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly string gitDirectory, commonDirectory;
    private long worktree, references;
    public bool Available { get; private set; } = true;
    public RepositoryVersion Version => new(Interlocked.Read(ref worktree), Interlocked.Read(ref references));

    internal RepositoryChangeMonitor(string root, string gitDirectory, string commonDirectory)
    {
        this.gitDirectory = gitDirectory;
        this.commonDirectory = commonDirectory;
        var roots = new[] { root, gitDirectory, commonDirectory }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            foreach (var dir in roots.Where(path => !roots.Any(parent => parent != path && Inside(parent, path))))
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                watchers.Add(watcher);
                watcher.Created += Changed; watcher.Changed += Changed; watcher.Deleted += Changed;
                watcher.Renamed += (_, e) => { Mark(e.OldFullPath); Mark(e.FullPath); };
                watcher.Error += (_, _) => { Interlocked.Increment(ref worktree); Interlocked.Increment(ref references); };
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            Available = false;
            Dispose();
        }
    }

    private static bool Inside(string dir, string path) => path.Equals(dir, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(dir) ? dir : dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private void Changed(object sender, FileSystemEventArgs e) => Mark(e.FullPath);
    private void Mark(string path)
    {
        var owner = Inside(gitDirectory, path) ? gitDirectory : Inside(commonDirectory, path) ? commonDirectory : null;
        if (owner == null) { Interlocked.Increment(ref worktree); return; }
        var item = Path.GetRelativePath(owner, path).Replace('\\', '/');
        if (item.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return;
        if (item is "index" or "info/exclude" or "info/sparse-checkout" || item.StartsWith("sharedindex."))
        {
            Interlocked.Increment(ref worktree);
            return;
        }
        // Reading status with core.fsmonitor can itself write daemon cookies here.
        // Only metadata that can change a repository view should invalidate it.
        var slash = item.IndexOf('/');
        var top = slash < 0 ? item : item[..slash];
        if (top is "HEAD" or "refs" or "packed-refs" or "reftable" or "logs" or "shallow" or
            "config" or "config.worktree" or "worktrees" or "modules" or "MERGE_HEAD" or "MERGE_MSG" or
            "CHERRY_PICK_HEAD" or "REVERT_HEAD" or "BISECT_START" or "rebase-merge" or "rebase-apply" or "sequencer")
            Interlocked.Increment(ref references);
    }

    public void Dispose()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }
}
