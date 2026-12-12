using System.Text.RegularExpressions;

namespace FluentGit.Core;

// The patch stays in a single string. Offsets are independent of the WinUI thread
// and only the displayed page needs strings, brushes or intraline tokenization.
public sealed partial class PatchIndex
{
    private readonly record struct Line(int Offset, int Length, int Number);
    private readonly record struct Row(char Kind, Line Left, Line Right);
    private readonly string _source;
    private readonly List<Row> _rows = [];
    private readonly List<int> _hunks = [];
    public IReadOnlyList<int> Hunks => _hunks;
    public int Count => _rows.Count;
    public const int PageSize = 1000;

    [GeneratedRegex(@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex Header();

    public PatchIndex(string source, bool split, bool includeFiles = false, CancellationToken token = default)
    {
        _source = source;
        var removed = new List<Line>();
        var added = new List<Line>();
        void Flush()
        {
            if (removed.Count == 0 && added.Count == 0) return;
            int count = split ? Math.Max(removed.Count, added.Count) : removed.Count;
            for (int i = 0; i < count; i++)
            {
                if (i % 1024 == 0) token.ThrowIfCancellationRequested();
                _rows.Add(new(split ? '|' : '-', i < removed.Count ? removed[i] : default, i < added.Count ? added[i] : default));
            }
            if (!split)
                for (int i = 0; i < added.Count; i++)
                {
                    if (i % 1024 == 0) token.ThrowIfCancellationRequested();
                    _rows.Add(new('+', i < removed.Count ? removed[i] : default, added[i]));
                }
            removed.Clear();
            added.Clear();
        }
        int oldNumber = 0, newNumber = 0;
        bool inside = false;
        token.ThrowIfCancellationRequested();
        for (int start = 0, next; start < source.Length; start = next)
        {
            token.ThrowIfCancellationRequested();
            int end = source.IndexOf('\n', start);
            if (end < 0) end = source.Length;
            next = end + 1;
            if (end > start && source[end - 1] == '\r') end--;
            var text = source.AsSpan(start, end - start);
            if (text.StartsWith("diff --git "))
            {
                Flush();
                inside = false;
                if (includeFiles) _rows.Add(new('@', new(start + 11, text.Length - 11, 0), default));
                continue;
            }
            if (text.StartsWith("@@ ") && Header().Match(text.ToString()) is { Success: true } match)
            {
                Flush();
                oldNumber = int.Parse(match.Groups[1].Value);
                newNumber = int.Parse(match.Groups[2].Value);
                inside = true;
                _hunks.Add(_rows.Count);
                _rows.Add(new('@', new(start, text.Length, 0), default));
                continue;
            }
            if (!inside || text.StartsWith("\\"))
            {
                Flush();
                if (!(text.StartsWith("index ") || text.StartsWith("--- ") || text.StartsWith("+++ ")))
                    _rows.Add(new('@', new(start, text.Length, 0), default));
                continue;
            }
            if (text.StartsWith("-")) removed.Add(new(start + 1, text.Length - 1, oldNumber++));
            else if (text.StartsWith("+")) added.Add(new(start + 1, text.Length - 1, newNumber++));
            else
            {
                Flush();
                _rows.Add(new(' ', new(start, text.Length, oldNumber++), new(0, 0, newNumber++)));
            }
        }
        Flush();
    }

    public (char Kind, int Old, int New, string Left, string Right) Read(int index)
    {
        var row = _rows[index];
        return (row.Kind, row.Left.Number, row.Right.Number, _source.Substring(row.Left.Offset, row.Left.Length),
            _source.Substring(row.Right.Offset, row.Right.Length));
    }

    public (int OldStart, int OldEnd, int NewStart, int NewEnd) HunkRange(int hunk)
    {
        int start = _hunks[hunk] + 1;
        int end = hunk + 1 < _hunks.Count ? _hunks[hunk + 1] : Count;
        int firstOld = 0, lastOld = 0, firstNew = 0, lastNew = 0;
        for (int i = start; i < end; i++)
        {
            var row = _rows[i];
            if (row.Left.Number > 0 && row.Kind != '+')
            {
                if (firstOld == 0) firstOld = row.Left.Number;
                lastOld = row.Left.Number;
            }
            if (row.Right.Number > 0 && row.Kind != '-')
            {
                if (firstNew == 0) firstNew = row.Right.Number;
                lastNew = row.Right.Number;
            }
        }
        return (firstOld, lastOld, firstNew, lastNew);
    }
}
