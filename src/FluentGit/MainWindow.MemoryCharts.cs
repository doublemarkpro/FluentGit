using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private static Border UsageCard(string name, long bytes, long? capacity, long limit, bool warning)
    {
        bool estimated = capacity is not > 0;
        if (estimated) capacity = limit;
        var card = new StackPanel { Spacing = 5 };
        var title = new Grid();
        title.ColumnDefinitions.Add(StarCol()); title.ColumnDefinitions.Add(AutoCol());
        string source = estimated ? L.Text("手填上限") : L.Text("链接容量");
        Place(title, Label(capacity > 0 ? $"{name}  ·  {source}" : name, 14, Ink, true));
        card.Children.Add(title);
        if (capacity is > 0)
        {
            var ratio = (double)bytes / capacity.Value;
            var color = warning ? "#913C38" : Green;
            Place(title, Label(ratio.ToString("P2"), 16, color, true), column: 1);
            card.Children.Add(new ProgressBar { Value = Math.Min(100, ratio * 100), Foreground = Brush(color) });
            card.Children.Add(Label($"{bytes:N0} / {capacity:N0} B   ·   " +
                (estimated ? L.Text("预算余量") : L.Text("剩余")) + $"  {capacity - bytes:N0} B", 12, Muted));
        }
        else card.Children.Add(Label($"{bytes:N0} B", 16, Green, true));
        return new Border { Background = Brush(Paper), BorderBrush = Brush(Line), BorderThickness = new(1),
            CornerRadius = new(8), Padding = new(14, 10, 14, 10), Child = card };
    }

    private static Grid ChartRow(string label, string detail, long bytes, long maximum, string color)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new(4, 5, 8, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(155) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(195) });
        row.ColumnDefinitions.Add(StarCol()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(92) });
        var caption = Label(label, 13, Ink, true);
        ToolTipService.SetToolTip(caption, label);
        Place(row, caption);
        var metadata = Label(detail, 12, Muted);
        ToolTipService.SetToolTip(metadata, detail);
        Place(row, metadata, column: 1);
        Place(row, new ProgressBar { Maximum = Math.Max(1, maximum), Value = bytes, Foreground = Brush(color),
            VerticalAlignment = VerticalAlignment.Center }, column: 2);
        var size = Label($"{bytes:N0} B", 12, color, true);
        size.HorizontalAlignment = HorizontalAlignment.Right;
        Place(row, size, column: 3);
        return row;
    }

    private static void DrawLayout(StackPanel panel, LinkerMap map)
    {
        if (map.Layout.Count == 0) { panel.Children.Add(Label(L.Text("此 MAP 未提供可识别的地址布局。"))); return; }
        var max = map.Layout.Max(s => s.Bytes);
        var format = map.Format == "Keil" ? "X8" : "X5";
        foreach (var segment in map.Layout)
            panel.Children.Add(ChartRow(segment.Name, $"0x{segment.First.ToString(format)}  –  0x{segment.Last.ToString(format)}", segment.Bytes,
                max, segment.Name == L.Text("未分配") ? Muted : segment.Name == "CSTACK" ? "#913C38" : Green));
    }

    private static void DrawTrend(StackPanel panel, MapChoice choice, IReadOnlyList<EngineeringEntry> versions, string root)
    {
        var points = versions.Where(e => EngineeringCatalog.SameRepo(e.Root, root) &&
            (choice.Entry == null || e.Manifest.Target.Equals(choice.Entry.Manifest.Target, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(e => e.Memory.Where(m => m.MapFile.Equals(Path.GetFileName(choice.Path), StringComparison.OrdinalIgnoreCase))
                .Select(m => (Entry: e, Memory: m))).OrderByDescending(p => p.Entry.Manifest.CreatedUtc).ToArray();
        if (points.Length == 0) { panel.Children.Add(Label(L.Text("归档同名 MAP 后可查看趋势。"))); return; }
        foreach (var group in points.GroupBy(p => (p.Entry.Manifest.Target, p.Memory.Format)))
        {
            panel.Children.Add(Label($"{group.Key.Target}   {group.Key.Format}", 14, Ink, true));
            var maxFlash = group.Max(x => x.Memory.Flash);
            var maxRam = group.Max(x => x.Memory.Ram);
            foreach (var (entry, memory) in group)
            {
                var manifest = entry.Manifest;
                var when = manifest.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd");
                panel.Children.Add(ChartRow(manifest.Version, when + "   ·   Flash", memory.Flash, maxFlash, Green));
                panel.Children.Add(ChartRow(manifest.Commit[..9], when + "   ·   RAM", memory.Ram, maxRam, "#355E86"));
            }
        }
    }
}
