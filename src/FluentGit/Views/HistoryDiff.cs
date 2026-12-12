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
    internal Lazy<InlineChanges>? Highlights { get; init; }
    internal IReadOnlyList<DiffSpan> RemovedSpans => Highlights?.Value.Removed ?? [];
    internal IReadOnlyList<DiffSpan> AddedSpans => Highlights?.Value.Added ?? [];
}

internal static class HistoryDiff
{
    internal static IReadOnlyList<HistoryDiffRow> Parse(string patch, bool split, bool includeFiles = false) =>
        ReadRows(new PatchIndex(patch, split, includeFiles), 0, int.MaxValue);

    internal static IReadOnlyList<HistoryDiffRow> ReadRows(PatchIndex patch, int start, int count)
    {
        var rows = new List<HistoryDiffRow>(Math.Min(count, patch.Count - start));
        for (int i = start; i < patch.Count && i - start < count; i++)
        {
            var (kind, old, current, left, right) = patch.Read(i);
            if (kind == '@') { rows.Add(Note(left)); continue; }
            var oldNumber = old == 0 ? "" : old.ToString();
            var newNumber = current == 0 ? "" : current.ToString();
            if (kind == ' ')
            {
                var content = left.Length == 0 ? "" : left[1..];
                rows.Add(new() { Text = left, Left = content, Right = content, OldNumber = oldNumber, NewNumber = newNumber });
                continue;
            }
            Lazy<InlineChanges>? spans = old > 0 && current > 0 ? new(() => DiffTokens.Compare(left, right)) : null;
            rows.Add(kind switch
            {
                '-' => new() { OldNumber = oldNumber, Text = "-" + left, Background = HistoryVisuals.Removed, Highlights = spans },
                '+' => new() { NewNumber = newNumber, Text = "+" + right, Background = HistoryVisuals.Added, Highlights = spans },
                _ => new() { OldNumber = oldNumber, NewNumber = newNumber, Left = left, Right = right, Highlights = spans,
                    LeftBackground = old > 0 ? HistoryVisuals.Removed : HistoryVisuals.Canvas,
                    RightBackground = current > 0 ? HistoryVisuals.Added : HistoryVisuals.Canvas }
            });
        }
        return rows;
    }

    private static HistoryDiffRow Note(string text) => new() { Text = text, Left = text, Right = "", Background = HistoryVisuals.Hunk,
        LeftBackground = HistoryVisuals.Hunk, RightBackground = HistoryVisuals.Hunk };
}
