using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FluentGit.Views;

internal enum DiffKind { Header, Context, Delete, Add, Note }

internal sealed record DiffLine(string Text, DiffKind Kind, int? OldLine, int? NewLine, int Hunk, int Offset);
internal sealed record DiffHunk(string Header, int OldStart, int NewStart, List<string> Body);

internal sealed class ChangesDiff
{
    private static readonly Regex HunkHeader = new(
        @"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@",
        RegexOptions.CultureInvariant);

    private readonly List<string> _prefix = [];
    private readonly List<DiffHunk> _hunks = [];
    private bool _lossyText;
    public List<DiffLine> Lines { get; } = [];

    public static ChangesDiff Parse(string patch, bool utf8 = true)
    {
        var result = new ChangesDiff();
        result._lossyText = !utf8 || patch.Contains('\uFFFD');
        if (patch.Length == 0)
            return result;

        var lines = patch.Split('\n');
        var count = lines.Length - (lines[^1].Length == 0 ? 1 : 0);
        int oldLine = 0, newLine = 0;
        DiffHunk? hunk = null;
        for (var i = 0; i < count; i++)
        {
            var raw = lines[i];
            if (raw.StartsWith("@@ ", StringComparison.Ordinal))
            {
                var match = HunkHeader.Match(raw);
                if (match.Success)
                {
                    oldLine = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    newLine = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                    hunk = new(raw, oldLine, newLine, []);
                    result._hunks.Add(hunk);
                    result.Lines.Add(new(raw, DiffKind.Header, null, null, result._hunks.Count - 1, -1));
                    continue;
                }
            }
            if (hunk is null)
            {
                result._prefix.Add(raw);
                continue;
            }

            var offset = hunk.Body.Count;
            hunk.Body.Add(raw);
            var h = result._hunks.Count - 1;
            var text = raw.Length == 0 ? "" : raw[1..].TrimEnd('\r');
            result.Lines.Add(raw.FirstOrDefault() switch
            {
                '+' => new(text, DiffKind.Add, null, newLine++, h, offset),
                '-' => new(text, DiffKind.Delete, oldLine++, null, h, offset),
                ' ' => new(text, DiffKind.Context, oldLine++, newLine++, h, offset),
                _ => new(raw.TrimEnd('\r'), DiffKind.Note, null, null, h, offset)
            });
        }

        if (result._hunks.Count == 0)
            result.Lines.AddRange(result._prefix.Select(x => new DiffLine(x.TrimEnd('\r'), DiffKind.Note, null, null, -1, -1)));
        return result;
    }

    private bool NewFile => _prefix.Contains("--- /dev/null");
    private bool DeletedFile => _prefix.Contains("+++ /dev/null");
    public bool CanPatch(int hunk) => !_lossyText && hunk >= 0 && hunk < _hunks.Count &&
        (NewFile || _prefix.Any(x => x.StartsWith("--- a/", StringComparison.Ordinal) || x.StartsWith("--- \"a/", StringComparison.Ordinal))) &&
        (DeletedFile || _prefix.Any(x => x.StartsWith("+++ b/", StringComparison.Ordinal) || x.StartsWith("+++ \"b/", StringComparison.Ordinal))) &&
        !_prefix.Any(x => x.StartsWith("rename ", StringComparison.Ordinal) || x.StartsWith("old mode ", StringComparison.Ordinal) ||
            x.EndsWith(" 160000", StringComparison.Ordinal) || x.EndsWith(" 120000", StringComparison.Ordinal));

    public bool CanPatchLines(int hunk) => CanPatch(hunk) && !_hunks[hunk].Body.Any(s => s.StartsWith('\\'));

    public string BuildPatch(int index, IReadOnlySet<int>? offsets, bool reverse)
    {
        if (!CanPatch(index) || (offsets is not null && !CanPatchLines(index)))
            throw new InvalidOperationException(L.Text("此更改需要按整个文件处理。"));

        var hunk = _hunks[index];
        var patch = new StringBuilder();
        var keepFile = offsets is not null && (reverse ? NewFile : DeletedFile) &&
            hunk.Body.Select((text, i) => (text, i)).Any(x => x.text.StartsWith(reverse ? '+' : '-') && !offsets.Contains(x.i));
        if (keepFile)
        {
            // Retaining some lines on the populated side means this is a
            // modification of the index file, not a creation or a deletion.
            var existing = _prefix.First(x => x.StartsWith(reverse ? "+++ " : "--- ", StringComparison.Ordinal))[4..];
            var nameAt = existing.StartsWith('"') ? 1 : 0;
            string WithSide(char side) => existing[..nameAt] + side + existing[(nameAt + 1)..];
            patch.Append(_prefix[0]).Append('\n')
                .Append("--- ").Append(WithSide('a')).Append('\n')
                .Append("+++ ").Append(WithSide('b')).Append('\n');
        }
        else foreach (var line in _prefix) patch.Append(line).Append('\n');
        if (offsets is null)
        {
            patch.Append(hunk.Header).Append('\n');
            foreach (var line in hunk.Body)
                patch.Append(line).Append('\n');
            return patch.ToString();
        }

        var body = new List<string>();
        int oldCount = 0, newCount = 0;
        for (var i = 0; i < hunk.Body.Count; i++)
        {
            var line = hunk.Body[i];
            if (line.Length == 0)
                continue;
            if (!offsets.Contains(i))
            {
                // Preserve the preimage of the operation. In reverse, the
                // preimage is the right side (the current index).
                if (line[0] == (reverse ? '-' : '+'))
                    continue;
                if (line[0] == (reverse ? '+' : '-'))
                    line = " " + line[1..];
            }
            if (line[0] != '+') oldCount++;
            if (line[0] != '-') newCount++;
            body.Add(line);
        }

        var start = reverse ? hunk.NewStart : hunk.OldStart;
        // In a zero-length range Git counts the preceding line.
        var beforeCount = reverse ? newCount : oldCount;
        var firstLine = start + (beforeCount == 0 ? 1 : 0);
        var oldStart = firstLine - (oldCount == 0 ? 1 : 0);
        var newStart = firstLine - (newCount == 0 ? 1 : 0);
        patch.Append(CultureInfo.InvariantCulture, $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@\n");
        foreach (var line in body)
            patch.Append(line).Append('\n');
        return patch.ToString();
    }
}
