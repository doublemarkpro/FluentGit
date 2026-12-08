using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryBrowser
{
    private sealed record SizeGroup(string Name, long Bytes, bool Directory, int Count);
    private static string BytesLabel(long b) => b < 1024 ? $"{b:N0} B" : b < 1024 * 1024 ? $"{b / 1024d:N1} KiB" : $"{b / (1024d * 1024):N1} MiB";

    private async Task SizesAsync(string rev, int id)
    {
        if (!(await repo.SnapshotAsync()).HasHead) { if (id == version) Place(this, Empty(L.Text("首个提交完成后即可查看文件大小。")), 1); return; }
        var sizes = await repo.BlobSizesAsync(rev);
        if (id != version) return;
        var body = new Grid { RowSpacing = 10 }; body.RowDefinitions.Add(AutoRow()); body.RowDefinitions.Add(StarRow());
        var head = Row(); var map = new Canvas { Background = Brush(CanvasColor) };
        var label = Label("", 13, Muted); var currentDir = ""; var groups = new List<SizeGroup>();
        var up = IconButton(L.Text("上一级"), "\uE74A", (_, _) => { });
        up.Click += (_, _) => { var cut = currentDir.LastIndexOf('/'); currentDir = cut < 0 ? "" : currentDir[..cut]; LoadDirectory(); };
        head.Children.Add(up); head.Children.Add(label); Place(body, head); Place(body, map, 1); Place(this, body, 1);
        void LoadDirectory()
        {
            var prefix = currentDir.Length == 0 ? "" : currentDir + "/";
            groups = sizes.Where(s => s.Path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(s => (relative: s.Path[prefix.Length..], s.Bytes))
                .GroupBy(s => s.relative.Split('/', 2)[0], StringComparer.Ordinal)
                .Select(g => new SizeGroup(g.Key, g.Sum(f => f.Bytes), g.First().relative.Contains('/'), g.Count()))
                .OrderByDescending(g => g.Bytes).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
            up.IsEnabled = currentDir.Length > 0; label.Text = L.Format($"{rev}   /{currentDir}    {BytesLabel(groups.Sum(g => g.Bytes))} · {groups.Sum(g => g.Count):N0} 个文件");
            Paint();
        }
        void Paint()
        {
            map.Children.Clear();
            if (map.ActualWidth < 1 || map.ActualHeight < 1 || groups.Count == 0) return;
            var weights = new double[groups.Count + 1];
            for (int i = 0; i < groups.Count; i++) weights[i + 1] = weights[i] + Math.Max(1, groups[i].Bytes);
            void Tile(int start, int end, Rect box)
            {
                if (box.Width < 1 || box.Height < 1) return;
                if (end - start == 1)
                {
                    var g = groups[start];
                    var item = new Button
                    {
                        Width = box.Width,
                        Height = box.Height,
                        Padding = new(4),
                        CornerRadius = new(3),
                        Background = Brush(g.Directory ? Tint : Paper),
                        BorderBrush = Brush(Line),
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Content = Label(g.Name + "\n" + BytesLabel(g.Bytes), 12, Ink, g.Directory)
                    };
                    ToolTipService.SetToolTip(item, L.Format($"{g.Name} · {BytesLabel(g.Bytes)} · {g.Count} 个文件"));
                    item.Click += async (_, _) =>
                    {
                        var path = currentDir == "" ? g.Name : currentDir + "/" + g.Name;
                        if (g.Directory) { currentDir = path; LoadDirectory(); }
                        else await window.RunAsync(L.Text("文件历史"), () => pathHistory(rev, path, false));
                    };
                    Canvas.SetLeft(item, box.X); Canvas.SetTop(item, box.Y); map.Children.Add(item); return;
                }
                double total = weights[end] - weights[start];
                int mid = Array.BinarySearch(weights, start + 1, end - start - 1, weights[start] + total / 2);
                if (mid < 0) mid = ~mid;
                mid = Math.Clamp(mid, start + 1, end - 1);
                if (mid > start + 1 && Math.Abs(weights[mid - 1] - weights[start] - total / 2) < Math.Abs(weights[mid] - weights[start] - total / 2)) mid--;
                var fraction = (weights[mid] - weights[start]) / total;
                if (box.Width >= box.Height) { var w = box.Width * fraction; Tile(start, mid, new(box.X, box.Y, w, box.Height)); Tile(mid, end, new(box.X + w, box.Y, box.Width - w, box.Height)); }
                else { var h = box.Height * fraction; Tile(start, mid, new(box.X, box.Y, box.Width, h)); Tile(mid, end, new(box.X, box.Y + h, box.Width, box.Height - h)); }
            }
            Tile(0, groups.Count, new(0, 0, map.ActualWidth, map.ActualHeight));
        }
        map.SizeChanged += (_, _) => Paint(); LoadDirectory();
    }
    private void Benchmark(int id)
    {
        var body = new StackPanel { Spacing = 12 };
        var result = new StackPanel { Spacing = 6 };
        var run = Button(L.Text("运行测量"), "\uE768", async (s, _) =>
        {
            var b = (Button)s; b.IsEnabled = false;
            try
            {
                await window.RunAsync(L.Text("测量 Git 性能"), async () =>
                {
                    var times = await repo.BenchmarkAsync();
                    if (id != version) return;
                    result.Children.Clear();
                    foreach (var t in times) result.Children.Add(Label($"{t.Operation}    {t.Elapsed.TotalMilliseconds:N1} ms", 14));
                });
            }
            finally { b.IsEnabled = true; }
        });
        body.Children.Add(Label(L.Text("测量本机 Git 读取当前仓库的用时。"), 14, Muted)); body.Children.Add(run); body.Children.Add(result); Place(this, body, 1);
    }
}
