using System.Globalization;
using System.Text.RegularExpressions;

namespace FluentGit.Core;

public sealed record GitLineRange(string Revision, string Path, int Start, int End);
public sealed record GitLineHistoryEntry(string Hash, string Author, DateTimeOffset Date, string Subject, string Patch);

public sealed partial class GitRepository
{
    public async Task<IReadOnlyList<GitLineHistoryEntry>> LineHistoryAsync(GitLineRange range, CancellationToken token = default)
    {
        if (range.Start < 1 || range.End < range.Start) throw new ArgumentOutOfRangeException(nameof(range));
        ArgumentException.ThrowIfNullOrWhiteSpace(range.Path);
        var hash = await ResolveCommitAsync(range.Revision, token).ConfigureAwait(false);
        var spec = FormattableString.Invariant($"{range.Start},{range.End}:{range.Path}");
        var output = await ReadPreviewAsync(["log", "--no-color", "--no-ext-diff", "--no-textconv", "--format=%x00%H%x00%an%x00%aI%x00%s%x00",
            "-L", spec, hash], token).ConfigureAwait(false);
        var parts = output.Split('\0');
        var history = new List<GitLineHistoryEntry>();
        for (var i = 1; i + 4 < parts.Length; i += 5)
            history.Add(new(parts[i], parts[i + 1], DateTimeOffset.Parse(parts[i + 2], CultureInfo.InvariantCulture), parts[i + 3], parts[i + 4].TrimStart('\r', '\n')));
        return history;
    }

    public async Task<GitLineRange?> WorkingLineRangeAsync(WorkingFile file, bool staged, int firstOld, int lastOld, CancellationToken token = default)
    {
        if (firstOld < 1 || lastOld < firstOld || file.Conflict || file.IndexStatus is '?' or 'A') return null;
        var head = await GitProcess.RunAsync(Root, ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], token).ConfigureAwait(false);
        if (head.ExitCode == 1) return null;
        var hash = head.EnsureSuccess().Trim();
        var indexPath = file.WorkTreeStatus is 'R' or 'C' && !staged ? file.OriginalPath ?? file.Path : file.Path;
        var headPath = file.IndexStatus is 'R' or 'C' ? file.OriginalPath ?? indexPath : indexPath;
        if (staged || !file.Staged) return new(hash, headPath, firstOld, lastOld);

        // Unstaged diff left-side numbers refer to the index. Translate through *all* preceding staged changes.
        var args = new List<string> { "diff", "--cached", "-U0", "--no-color", "--no-ext-diff", "--no-textconv",
            "--find-renames", hash, "--", headPath };
        if (indexPath != headPath) args.Add(indexPath);
        var patch = await ReadAsync(args, token).ConfigureAwait(false);
        var from = int.MaxValue;
        var to = 0;
        int cursor = 1, delta = 0;
        void MapUnchanged(int a, int b)
        {
            var start = Math.Max(a, firstOld);
            var end = Math.Min(b, lastOld);
            if (start <= end) { from = Math.Min(from, start + delta); to = Math.Max(to, end + delta); }
        }
        foreach (Match h in LineHistoryHunk().Matches(patch))
        {
            var oldStart = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture);
            var oldCount = h.Groups[2].Success ? int.Parse(h.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
            var newStart = int.Parse(h.Groups[3].Value, CultureInfo.InvariantCulture);
            var newCount = h.Groups[4].Success ? int.Parse(h.Groups[4].Value, CultureInfo.InvariantCulture) : 1;
            if (newCount == 0) newStart++;
            MapUnchanged(cursor, newStart - 1);
            // A replacement traces to its complete committed preimage; an index-only insertion has no predecessor.
            if (oldCount > 0 && newCount > 0 && firstOld < newStart + newCount && lastOld >= newStart)
            {
                from = Math.Min(from, oldStart); to = Math.Max(to, oldStart + oldCount - 1);
            }
            cursor = newStart + newCount;
            delta += oldCount - newCount;
        }
        MapUnchanged(cursor, lastOld);
        return to == 0 ? null : new(hash, headPath, from, to);
    }

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LineHistoryHunk();
}
