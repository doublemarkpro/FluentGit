using System.Globalization;

namespace FluentGit.Core;

public enum SearchField { Commit, Path, ChangedLines }
public sealed record RepositoryMatch(string Root, GitCommit Commit);
public sealed record RepositorySearchResult(IReadOnlyList<RepositoryMatch> Hits,
    IReadOnlyList<string> Failed, int Truncated);
public sealed record FileEvent(string Hash, string Subject, string Author, DateTimeOffset Date, CommitFile File);
public sealed record BranchDifference(GitComparison Changes, IReadOnlyList<GitCommit> Left, IReadOnlyList<GitCommit> Right);

public sealed partial class GitRepository
{
    // No fetch, credentials or shared mutable UI state. Keep failures scoped to the affected repository.
    public static async Task<RepositorySearchResult> SearchRepositoriesAsync(IEnumerable<string> paths,
        string query, SearchField field, int limitPerRepository = 100, IProgress<(int Done, int Total)>? progress = null,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerRepository, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limitPerRepository, 1000);
        var term = query.Trim();
        if (term.Length == 0 || term.Contains('\0') || term.Contains('\n') || term.Length > 512)
            throw new ArgumentException(L.Text("请输入 1 到 512 个字符的单行搜索内容。"));
        var roots = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var hits = new System.Collections.Concurrent.ConcurrentBag<RepositoryMatch>();
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        int done = 0, truncated = 0;
        bool Contains(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(roots, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token },
            async (root, ct) =>
            {
                try
                {
                    var repo = await OpenAsync(root, ct).ConfigureAwait(false);
                    if (!Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).Equals(
                        Path.TrimEndingDirectorySeparator(repo.Root), StringComparison.OrdinalIgnoreCase))
                        throw new IOException();
                    var seen = new HashSet<string>();
                    int count = 0;
                    const int size = 300;
                    for (int skip = 0; ; skip += size)
                    {
                        ct.ThrowIfCancellationRequested();
                        var page = await repo.HistoryAsync(skip: skip, take: size, includeStashes: false, cancellationToken: ct)
                            .ConfigureAwait(false);
                        var matches = field switch
                        {
                            SearchField.Path => await repo.FindPathMatchesAsync(page, term, ct).ConfigureAwait(false),
                            SearchField.ChangedLines => await repo.FindChangedTextAsync(page, term, cancellationToken: ct).ConfigureAwait(false),
                            _ => null
                        };
                        foreach (var commit in page)
                        {
                            if (!(matches?.Contains(commit.Hash) ?? (Contains(commit.Subject) || Contains(commit.Body) ||
                                    Contains(commit.Author) || Contains(commit.Email) || Contains(commit.Hash)))) continue;
                            if (!seen.Add(commit.Hash)) continue;
                            if (count++ == limitPerRepository) { Interlocked.Increment(ref truncated); return; }
                            hits.Add(new(root, commit));
                        }
                        if (page.Count < size) break;
                    }
                }
                catch (Exception ex) when (ex is IOException or GitException or UnauthorizedAccessException or ArgumentException or FormatException)
                { errors.Add(root); }
                finally { progress?.Report((Interlocked.Increment(ref done), roots.Length)); }
            }).ConfigureAwait(false);
        return new(hits.OrderByDescending(x => x.Commit.CommitterDate).ThenBy(x => x.Root).ToArray(),
            errors.Order().ToArray(), truncated);
    }

    public async Task<BranchDifference> BranchDifferenceAsync(string left, string right, CancellationToken token = default)
    {
        var comparison = await CompareAsync(left, right, token).ConfigureAwait(false);
        var sides = await Task.WhenAll(
            HistoryAsync($"{comparison.RightHash}..{comparison.LeftHash}", take: int.MaxValue, cancellationToken: token),
            HistoryAsync($"{comparison.LeftHash}..{comparison.RightHash}", take: int.MaxValue, cancellationToken: token))
            .ConfigureAwait(false);
        return new(comparison, sides[0], sides[1]);
    }

    public async Task<IReadOnlyList<FileEvent>> FileTimelineAsync(string reference, string path,
        CancellationToken token = default)
    {
        var head = await ResolveCommitAsync(reference, token).ConfigureAwait(false);
        var key = HasReplacementRefs ? null : HistoryContext() + '\0' + head + '\0' + path;
        token.ThrowIfCancellationRequested();
        if (key != null && Timelines.TryGet(key, out var cached)) return cached;
        var records = Fields(await ReadAsync(["log", "--no-show-signature", "--no-notes", "--follow", "--find-renames",
            "--name-status", "-z", "--format=%x00%H%x00%an%x00%aI%x00%s", head, "--", path], token).ConfigureAwait(false));
        var events = new List<FileEvent>();
        // With --follow Git supplies the historical path, including the pre-rename name on older rows.
        for (int i = 0; i < records.Length;)
        {
            token.ThrowIfCancellationRequested();
            if (records[i++].Length != 0 || i + 4 > records.Length) throw new InvalidDataException();
            var hash = records[i++];
            var author = records[i++];
            var date = DateTimeOffset.Parse(records[i++], CultureInfo.InvariantCulture);
            var subject = records[i++];
            while (i < records.Length && records[i].Length > 0)
            {
                var status = records[i++].TrimStart('\r', '\n');
                string? from = status[0] is 'R' or 'C' ? records[i++] : null;
                events.Add(new(hash, subject, author, date, new(records[i++], status, from)));
            }
        }
        var timeline = events.AsReadOnly();
        if (key != null) Timelines.Store(key, timeline, 320L * events.Count + records.Sum(r => 2L * r.Length));
        return timeline;
    }

    public async Task<string> TimelineDiffAsync(FileEvent left, FileEvent right, CancellationToken token = default)
    {
        if (left.File.Status == "D" || right.File.Status == "D")
            throw new InvalidOperationException(L.Text("请选择两个仍有文件内容的版本。"));
        return await ReadPreviewAsync(["diff", "--no-ext-diff", "--no-textconv", "--no-color",
            RefArgument(left.Hash) + ":" + left.File.Path, RefArgument(right.Hash) + ":" + right.File.Path, "--"], token)
            .ConfigureAwait(false);
    }

    public async Task<byte[]> BinaryBlobAsync(string revision, string path, CancellationToken token = default)
    {
        string id = await ResolveCommitAsync(revision, token).ConfigureAwait(false) + ":" + path;
        if (long.Parse((await ReadAsync(["cat-file", "-s", id], token).ConfigureAwait(false)).Trim(),
                CultureInfo.InvariantCulture) > BinaryDifference.MaxBytes)
            throw new IOException(L.Text("十六进制对比支持每个文件最多 32 MB。"));
        return await GitProcess.BlobAsync(Root, id, token).ConfigureAwait(false);
    }
}
