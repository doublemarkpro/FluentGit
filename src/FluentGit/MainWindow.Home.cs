using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using Windows.Foundation;
using static FluentGit.Chrome;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private ScrollViewer Home()
    {
        var body = new StackPanel { Padding = new(40, 30, 40, 36), MaxWidth = 1180, Spacing = 28, HorizontalAlignment = HorizontalAlignment.Center };
        var hero = new Grid { Background = Brush("#123F36"), CornerRadius = new(14), MinHeight = 234, ColumnSpacing = 10 };
        hero.ColumnDefinitions.Add(StarCol()); hero.ColumnDefinitions.Add(new() { Width = new(.92, GridUnitType.Star) });
        var lead = new StackPanel { Padding = new(34, 26, 12, 26), VerticalAlignment = VerticalAlignment.Center, Spacing = 7 };
        lead.Children.Add(Label(L.Text("仓库中心"), 38, "#F2FBF3", true));
        var caption = Label(L.Text("选择一个本地仓库，查看提交与工作区更改。"), 15, "#C3D9CE");
        caption.TextWrapping = TextWrapping.Wrap;
        lead.Children.Add(caption);
        var open = Button(L.Text("打开本地仓库"), "\uE8E5", async (_, _) => await OpenFolderAsync());
        open.Margin = new(0, 15, 0, 0); open.Background = Brush("#E4F3D8"); open.BorderThickness = new(0); open.Padding = new(16, 10, 16, 10);
        lead.Children.Add(open); Place(hero, lead);
        var sketch = BranchSketch(); Place(hero, sketch, column: 1);
        hero.SizeChanged += (_, ev) => { sketch.Visibility = ev.NewSize.Width < 620 ? Visibility.Collapsed : Visibility.Visible;
            hero.ColumnDefinitions[1].Width = ev.NewSize.Width < 620 ? new(0) : new(.92, GridUnitType.Star); };
        body.Children.Add(hero);

        var actions = new Grid { ColumnSpacing = 14 };
        actions.ColumnDefinitions.Add(StarCol()); actions.ColumnDefinitions.Add(StarCol());
        Button ActionCard(string title, string info, string glyph, string iconColor, string tile, Func<Task> action)
        {
            var grid = new Grid { ColumnSpacing = 14 };
            grid.ColumnDefinitions.Add(AutoCol()); grid.ColumnDefinitions.Add(StarCol()); grid.ColumnDefinitions.Add(AutoCol());
            Place(grid, new Border { Width = 42, Height = 42, Background = Brush(tile), CornerRadius = new(11), Child = Icon(glyph, 19, iconColor) });
            var copy = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Label(title, 16, Ink, true)); copy.Children.Add(Label(info, 12, Muted));
            Place(grid, copy, column: 1); Place(grid, Icon("\uE76C", 12), column: 2);
            var button = new Button { Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Brush(Paper), BorderBrush = Brush(Line), BorderThickness = new(1), CornerRadius = new(10), Padding = new(18, 17, 18, 17) };
            button.Click += async (_, _) => await action(); Chrome.Name(button, title);
            return button;
        }
        Place(actions, ActionCard(L.Text("克隆仓库"), L.Text("从远程地址下载到本机"), "\uE896", "#196B5B", "#DFF0E8", () => CreateAsync(true)));
        Place(actions, ActionCard(L.Text("新建仓库"), L.Text("在本地目录初始化 Git"), "\uE8F4", "#876126", "#F6ECD5", () => CreateAsync(false)), column: 1);
        actions.RowDefinitions.Add(AutoRow()); actions.RowDefinitions.Add(AutoRow()); actions.RowSpacing = 10;
        var development = ActionCard(L.Text("开发活动"), L.Text("按时间线和日历查看多个仓库的提交"), "\uE787", "#355E86", "#E9F0F6", ShowDevelopmentActivityAsync);
        Grid.SetColumnSpan(development, 2); Place(actions, development, row: 1);
        body.Children.Add(actions);

        var recentPanel = new StackPanel { Spacing = 12 };
        recentPanel.Children.Add(Label(L.Text("最近打开"), 22, Ink, true));
        var list = new StackPanel { Spacing = 1 };
        var card = new Border { Background = Brush(Paper), BorderBrush = Brush(Line), BorderThickness = new(1), CornerRadius = new(10), Child = list };
        if (recent.Paths.Count == 0)
        {
            var empty = Row(15); empty.Padding = new(21, 23, 21, 23);
            empty.Children.Add(Icon("\uE81C", 23, "#6E8D7F"));
            var words = new StackPanel { Spacing = 2 };
            words.Children.Add(Label(L.Text("暂无最近仓库"), 14, Ink, true));
            words.Children.Add(Label(L.Text("打开过的仓库会显示在这里。"), 12, Muted));
            empty.Children.Add(words); list.Children.Add(empty);
        }
        foreach (var path in recent.Paths)
        {
            var grid = new Grid { Padding = new(8, 2, 10, 2), ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(StarCol()); grid.ColumnDefinitions.Add(AutoCol());
            var entry = Row(13);
            entry.Children.Add(Icon("\uE8B7", 18, Green));
            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(Label(System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path, 14, Ink, true));
            text.Children.Add(Label(path, 12, Muted)); entry.Children.Add(text);
            var pick = new Button { Content = entry, Padding = new(12, 9, 12, 9), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            Chrome.Name(pick, L.Text("打开 ") + path);
            pick.Click += async (_, _) => await OpenAsync(path);
            Place(grid, pick);
            var menu = new MenuFlyout();
            menu.Items.Add(Item(L.Text("从最近列表移除"), () => { recent.Forget(path); ShowHome(); return Task.CompletedTask; }));
            var more = IconButton(L.Text("仓库选项"), "\uE712", (_, _) => { }); more.Flyout = menu;
            Place(grid, more, column: 1); list.Children.Add(grid);
        }
        recentPanel.Children.Add(card); body.Children.Add(recentPanel);
        var scroll = new ScrollViewer { Content = body, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SizeChanged += (_, args) =>
        {
            body.Width = Math.Min(args.NewSize.Width, 1180);
            body.Padding = args.NewSize.Width < 650 ? new(16, 16, 16, 24) : new(40, 30, 40, 36);
        };
        return scroll;
    }

    private static Viewbox BranchSketch()
    {
        var canvas = new Canvas { Width = 444, Height = 184, IsHitTestVisible = false };
        void Add(UIElement el, double x, double y) { Canvas.SetLeft(el, x); Canvas.SetTop(el, y); canvas.Children.Add(el); }
        for (int x = 12; x < 444; x += 18)
            for (int y = 8; y < 184; y += 18)
                Add(new Ellipse { Width = 1.5, Height = 1.5, Fill = Brush("#386153") }, x, y);
        void Track(string color, Point start, params (Point first, Point second, Point end)[] segments)
        {
            var figure = new PathFigure { StartPoint = start, IsClosed = false };
            foreach (var s in segments) figure.Segments.Add(new BezierSegment { Point1 = s.first, Point2 = s.second, Point3 = s.end });
            var geometry = new PathGeometry(); geometry.Figures.Add(figure);
            canvas.Children.Add(new ShapePath { Data = geometry, Stroke = Brush(color), StrokeThickness = 3, StrokeEndLineCap = PenLineCap.Round, StrokeStartLineCap = PenLineCap.Round });
        }
        Track("#BBDFA0", new(13, 101), (new(88,101), new(236,101), new(408,101)));
        Track("#65B99C", new(65,101), (new(100,101),new(94,48),new(135,48)), (new(145,48),new(205,48),new(220,48)), (new(268,48),new(260,101),new(306,101)));
        Track("#D9A76B", new(138,101), (new(171,101),new(177,148),new(211,148)), (new(238,148),new(241,148),new(260,148)));
        void Node(double x, double y, string color)
        {
            Add(new Ellipse { Width = 13, Height = 13, Fill = Brush("#123F36"), Stroke = Brush(color), StrokeThickness = 3 }, x - 6.5, y - 6.5);
        }
        foreach (double x in new[] { 32, 65, 138, 216, 306, 388 }) Node(x, 101, "#C9E6A8");
        Node(149,48,"#7ED6B7"); Node(218,48,"#7ED6B7"); Node(233,148,"#EBC187");
        void Tag(string text, double x, double y, string bg, string fg)
        {
            var label = Label(text, 12, fg, true);
            Add(new Border { Child = label, Background = Brush(bg), Padding = new(8, 2, 8, 3), CornerRadius = new(4) }, x, y);
        }
        Tag("main", 352, 65, "#CAEDA7", "#173E33"); Tag("feature", 155, 12, "#285F50", "#B4E4CE"); Tag("v1.0", 272, 135, "#4D5040", "#F4DAA9");
        return new Viewbox { Child = canvas, Stretch = Stretch.Uniform, Margin = new(8, 18, 25, 12) };
    }
}
