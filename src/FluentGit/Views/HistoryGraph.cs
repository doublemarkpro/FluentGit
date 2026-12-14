using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace FluentGit.Views;

// Each pending lane identifies a parent that an earlier row has yet to reach.
// Its color travels with that parent when another lane ends or a merge splits.
internal sealed class HistoryGraph
{
    private sealed record Lane(string Hash, int Color);
    private List<Lane> _lanes = [];
    private int _nextColor;
    private readonly Dictionary<(int Count, int Slot, int Color, bool Incoming), Dictionary<int, PathGeometry>> _linear = new();
    private const double Step = 13;
    private const double Mid = 18;
    private static double X(int slot) => 8 + Step * slot;

    public HistoryGraphRow Add(GitCommit commit, bool isolated, bool firstParent = false, bool collapsed = false)
    {
        if (isolated)
            return new HistoryGraphRow(commit, new Dictionary<int, PathGeometry>(), X(0), 0, 20);

        var before = _lanes;
        var slot = before.FindIndex(lane => lane.Hash == commit.Hash);
        var hasIncoming = slot >= 0;
        if (!hasIncoming)
            slot = before.Count;

        var color = hasIncoming ? before[slot].Color : _nextColor++ % 6;
        var after = before.Where(lane => lane.Hash != commit.Hash).ToList();
        var insert = Math.Min(slot, after.Count);
        var parentCount = firstParent || collapsed ? Math.Min(commit.Parents.Count, 1) : commit.Parents.Count;
        for (var i = 0; i < parentCount; i++)
        {
            var parent = commit.Parents[i];
            if (after.Exists(lane => lane.Hash == parent)) continue;
            after.Insert(insert++, new Lane(parent, i == 0 ? color : _nextColor++ % 6));
        }

        var width = X(Math.Max(slot, Math.Max(before.Count, after.Count) - 1)) + 10;
        // Adjacent single-lane commits all draw the same two edges. Share the immutable
        // geometry within this view instead of allocating WinUI objects per commit.
        var linear = parentCount == 1 && slot == 0 && before.Count <= 1 && after.Count == 1;
        var key = (before.Count, slot, color, hasIncoming);
        if (linear && _linear.TryGetValue(key, out var cached))
        {
            _lanes = after;
            return new HistoryGraphRow(commit, cached, X(slot), color, width) { Collapsed = collapsed };
        }
        var lines = new Dictionary<int, PathGeometry>();
        for (var i = 0; i < before.Count; i++)
        {
            var lane = before[i];
            if (i == slot) Edge(lines, lane.Color, X(i), 0, X(i), Mid);
            else Edge(lines, lane.Color, X(i), 0, X(after.FindIndex(l => l.Hash == lane.Hash)), Mid * 2);
        }
        foreach (var parent in commit.Parents.Take(parentCount).Distinct())
        {
            var parentSlot = after.FindIndex(lane => lane.Hash == parent);
            Edge(lines, after[parentSlot].Color, X(slot), Mid, X(parentSlot), Mid * 2);
        }
        _lanes = after;
        if (linear) _linear[key] = lines;
        return new HistoryGraphRow(commit, lines, X(slot), color, width) { Collapsed = collapsed };
    }

    private static void Edge(Dictionary<int, PathGeometry> lines, int color, double x1, double y1, double x2, double y2)
    {
        if (!lines.TryGetValue(color, out var geometry))
            lines[color] = geometry = new PathGeometry();
        var figure = new PathFigure { StartPoint = new Point(x1, y1), IsFilled = false };
        var y = (y1 + y2) / 2;
        figure.Segments.Add(new BezierSegment { Point1 = new Point(x1, y), Point2 = new Point(x2, y), Point3 = new Point(x2, y2) });
        geometry.Figures.Add(figure);
    }
}

[Bindable]
public sealed class HistoryGraphRow : System.ComponentModel.INotifyPropertyChanged
{
    private readonly IReadOnlyDictionary<int, PathGeometry> _lines;
    private readonly int _color;
    internal HistoryGraphRow(GitCommit commit, IReadOnlyDictionary<int, PathGeometry> lines, double center, int color, double width)
    {
        Commit = commit;
        _lines = lines;
        _color = color;
        NodeLeft = center - 4;
        LaneWidth = width;
        var refs = commit.Refs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Reference = (refs.FirstOrDefault() ?? "").Replace("HEAD -> ", "").Replace("tag: ", "");
        if (refs.Length > 1) Reference += $"  +{refs.Length - 1}";
    }

    public GitCommit Commit { get; }
    internal bool Collapsed { get; set; }
    public int FirmwareCount { get; internal set; }
    public Visibility FirmwareVisibility => FirmwareCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string FirmwareBadge => FirmwareCount.ToString();
    public string Subject => Collapsed ? "▸  " + Commit.Subject : Commit.Subject;
    public string Author => Commit.Author;
    public string Hash => Commit.ShortHash;
    public string Date => Commit.Date.ToLocalTime().ToString("MM-dd");
    public string Metadata => $"{Hash}  ·  {Author}  ·  {Date}";
    public string Reference { get; }
    public Visibility ReferenceVisibility => Reference.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public double NodeLeft { get; }
    internal double LaneWidth { get; }
    public double GraphWidth { get; internal set; }
    public Visibility AuthorVisibility { get; private set; }
    public Visibility DateVisibility { get; private set; }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public Visibility CompactVisibility { get; private set; } = Visibility.Collapsed;
    public Visibility TableVisibility => CompactVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    internal void SetColumns(Visibility author, Visibility date, bool compact)
    {
        var mode = compact ? Visibility.Visible : Visibility.Collapsed;
        if (mode != CompactVisibility)
        {
            CompactVisibility = mode;
            PropertyChanged?.Invoke(this, new(nameof(CompactVisibility)));
            PropertyChanged?.Invoke(this, new(nameof(TableVisibility)));
        }
        if (AuthorVisibility != author) { AuthorVisibility = author; PropertyChanged?.Invoke(this, new(nameof(AuthorVisibility))); }
        if (DateVisibility != date) { DateVisibility = date; PropertyChanged?.Invoke(this, new(nameof(DateVisibility))); }
    }
    public Brush NodeBrush => HistoryVisuals.BranchBrushes[_color];
    public Brush Branch0 => HistoryVisuals.BranchBrushes[0];
    public Brush Branch1 => HistoryVisuals.BranchBrushes[1];
    public Brush Branch2 => HistoryVisuals.BranchBrushes[2];
    public Brush Branch3 => HistoryVisuals.BranchBrushes[3];
    public Brush Branch4 => HistoryVisuals.BranchBrushes[4];
    public Brush Branch5 => HistoryVisuals.BranchBrushes[5];
    public PathGeometry? Line0 => _lines.GetValueOrDefault(0);
    public PathGeometry? Line1 => _lines.GetValueOrDefault(1);
    public PathGeometry? Line2 => _lines.GetValueOrDefault(2);
    public PathGeometry? Line3 => _lines.GetValueOrDefault(3);
    public PathGeometry? Line4 => _lines.GetValueOrDefault(4);
    public PathGeometry? Line5 => _lines.GetValueOrDefault(5);
}
