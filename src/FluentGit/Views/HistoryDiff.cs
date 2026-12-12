using System.Text.RegularExpressions;
using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace FluentGit.Views;

[Bindable]
public sealed class HistoryFileRow
{
    public HistoryFileRow(string path, string status, string? originalPath = null)
    {
        Path = path;
        OriginalPath = originalPath;
        Status = status;
        var slash = path.LastIndexOf('/');
        Name = slash < 0 ? path : path[(slash + 1)..];
        Folder = slash < 0 ? "" : path[..slash];
    }
    public string Path { get; }
    public string? OriginalPath { get; }
    public string Status { get; }
    public string Name { get; }
    public string Folder { get; }
    public string Mark => Status.Length == 0 ? "·" : Status[..1];
    public Visibility FolderVisibility => Folder.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Brush MarkBackground => Mark switch { "D" => HistoryVisuals.Removed, "A" => HistoryVisuals.Added, _ => HistoryVisuals.Hunk };
    public Brush MarkForeground => Mark switch { "D" => HistoryVisuals.Brush("#A44543"), "A" => HistoryVisuals.Accent, _ => HistoryVisuals.Muted };
}

[Bindable]
public sealed class HistoryDiffRow
{
    public string OldNumber { get; internal set; } = "";
    public string NewNumber { get; internal set; } = "";
    public string Text { get; internal set; } = "";
    public string Left { get; internal set; } = "";
    public string Right { get; internal set; } = "";
    public Brush Background { get; internal set; } = HistoryVisuals.White;
    public Brush LeftBackground { get; internal set; } = HistoryVisuals.White;
    public Brush RightBackground { get; internal set; } = HistoryVisuals.White;
    internal IReadOnlyList<DiffSpan> RemovedSpans { get; set; } = [];
    internal IReadOnlyList<DiffSpan> AddedSpans { get; set; } = [];
}

internal static partial class HistoryDiff
{
    [GeneratedRegex(@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();

    internal static IReadOnlyList<HistoryDiffRow> Parse(string patch, bool split, bool includeFiles = false)
    {
        var rows = new List<HistoryDiffRow>();
        var removals = new List<(string Number, string Text)>();
        var additions = new List<(string Number, string Text)>();
        int oldLine = 0, newLine = 0;
        var inside = false;

        void Flush()
        {
            if (removals.Count == 0 && additions.Count == 0) return;
            var unifiedOld = split ? null : new List<HistoryDiffRow>();
            var unifiedNew = split ? null : new List<HistoryDiffRow>();
            for (var i = 0; i < Math.Max(removals.Count, additions.Count); i++)
            {
                var hasOld = i < removals.Count;
                var hasNew = i < additions.Count;
                var spans = hasOld && hasNew ? DiffTokens.Compare(removals[i].Text, additions[i].Text) : new InlineChanges([], []);
                if (!split)
                {
                    if (hasOld) unifiedOld!.Add(new HistoryDiffRow { OldNumber = removals[i].Number, Text = "-" + removals[i].Text,
                        Background = HistoryVisuals.Removed, RemovedSpans = spans.Removed });
                    if (hasNew) unifiedNew!.Add(new HistoryDiffRow { NewNumber = additions[i].Number, Text = "+" + additions[i].Text,
                        Background = HistoryVisuals.Added, AddedSpans = spans.Added });
                    continue;
                }
                rows.Add(new HistoryDiffRow { OldNumber = hasOld ? removals[i].Number : "", NewNumber = hasNew ? additions[i].Number : "",
                    Left = hasOld ? removals[i].Text : "", Right = hasNew ? additions[i].Text : "",
                    RemovedSpans = spans.Removed, AddedSpans = spans.Added,
                    LeftBackground = hasOld ? HistoryVisuals.Removed : HistoryVisuals.Canvas,
                    RightBackground = hasNew ? HistoryVisuals.Added : HistoryVisuals.Canvas });
            }
            if (!split) { rows.AddRange(unifiedOld!); rows.AddRange(unifiedNew!); }
            removals.Clear();
            additions.Clear();
        }

        using var reader = new StringReader(patch);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                inside = false;
                if (includeFiles) rows.Add(Note(line["diff --git ".Length..]));
                continue;
            }
            var header = HunkHeader().Match(line);
            if (header.Success)
            {
                Flush();
                oldLine = int.Parse(header.Groups[1].Value);
                newLine = int.Parse(header.Groups[2].Value);
                inside = true;
                rows.Add(Note(line));
                continue;
            }
            if (!inside)
            {
                if (!(line.StartsWith("index ") || line.StartsWith("--- ") || line.StartsWith("+++ "))) rows.Add(Note(line));
                continue;
            }
            var sign = line.Length == 0 ? ' ' : line[0];
            if (sign == '\\') { Flush(); rows.Add(Note(line)); continue; }
            var content = line.Length == 0 ? "" : line[1..];
            var old = sign == '+' ? "" : (oldLine++).ToString();
            var current = sign == '-' ? "" : (newLine++).ToString();
            if (sign == '+') additions.Add((current, content));
            else if (sign == '-') removals.Add((old, content));
            else
            {
                Flush();
                rows.Add(new HistoryDiffRow { Text = line, Left = content, Right = content, OldNumber = old, NewNumber = current });
            }
        }
        Flush();
        return rows;
    }

    private static HistoryDiffRow Note(string text) => new() { Text = text, Left = text, Right = "", Background = HistoryVisuals.Hunk,
        LeftBackground = HistoryVisuals.Hunk, RightBackground = HistoryVisuals.Hunk };
}
