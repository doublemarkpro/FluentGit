using System.Diagnostics;

namespace FluentGit.Core;

public sealed record RepositoryScan(IReadOnlyList<string> Roots, int Skipped);
public sealed record RepositoryScanProgress(string Directory, int Scanned, int Remaining, int Repositories)
{
    // The denominator grows as subdirectories are discovered. Only exhaustion of the queue means 100%.
    public int EstimatedPercent => Remaining == 0 ? 100 : (int)(100d * Scanned / (Scanned + (double)Remaining));
}

public static class RepositoryDiscovery
{
    public static Task<RepositoryScan> ScanAsync(string folder, CancellationToken token = default, IProgress<RepositoryScanProgress>? progress = null) => Task.Run(async () =>
    {
        var pending = new Stack<string>();
        pending.Push(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        var roots = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        int skipped = 0, scanned = 0;
        string current = pending.Peek();
        var clock = Stopwatch.StartNew();
        void Report(bool force = false, bool finished = false)
        {
            if (progress == null || !force && clock.ElapsedMilliseconds < 125) return;
            progress.Report(new(current, scanned, pending.Count + (finished ? 0 : 1), roots.Count));
            clock.Restart();
        }
        while (pending.TryPop(out var path))
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetFileName(path).Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            current = path;
            Report(force: scanned == 0);
            var marker = Path.Combine(path, ".git");
            try
            {
                if (Directory.Exists(marker) || File.Exists(marker) ||
                    File.Exists(Path.Combine(path, "HEAD")) && Directory.Exists(Path.Combine(path, "objects")))
                {
                    try
                    {
                        var repo = await GitRepository.OpenAsync(path, token).ConfigureAwait(false);
                        if (StringComparer.OrdinalIgnoreCase.Equals(repo.Root, path))
                        {
                            roots.Add(repo.Root);
                            if (repo.IsBare) continue;
                        }
                    }
                    catch (GitException) { skipped++; }
                }
                foreach (var child in Directory.EnumerateDirectories(path, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Path.GetFileName(child).Equals(".git", StringComparison.OrdinalIgnoreCase)) pending.Push(child);
                    Report();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
            finally { scanned++; }
        }
        token.ThrowIfCancellationRequested();
        Report(force: true, finished: true);
        return new RepositoryScan(roots.ToArray(), skipped);
    }, token);
}
