using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private ScrollViewer Home()
    {
        var scroll = new ScrollViewer { HorizontalContentAlignment = HorizontalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new StackPanel { Padding = new(40, 30, 40, 36), MaxWidth = 1180, Spacing = 28, HorizontalAlignment = HorizontalAlignment.Center };
        var hero = new Grid { Background = Brush("#123F36"), CornerRadius = new(14), MinHeight = 234, ColumnSpacing = 10 };
        hero.ColumnDefinitions.Add(StarCol()); hero.ColumnDefinitions.Add(new() { Width = new(.92, GridUnitType.Star) });
        var lead = new StackPanel { Padding = new(34, 26, 12, 26), VerticalAlignment = VerticalAlignment.Center, Spacing = 7 };
        lead.Children.Add(Label(L.Text("仓库中心"), 38, "#F2FBF3", true));
        var caption = Label(L.Text("选择一个本地仓库，查看提交与工作区更改。"), 15, "#C3D9CE");
        caption.TextWrapping = TextWrapping.Wrap;
        lead.Children.Add(caption);
        Place(hero, lead);
        string? replayRoot = lastRepositoryRoot ?? recent.Paths.FirstOrDefault(Directory.Exists);
        var sketch = new Views.RepositoryReplay(scroll, replayRoot);
        Place(hero, sketch, column: 1);
        hero.SizeChanged += (_, ev) => { sketch.Visibility = ev.NewSize.Width < 620 ? Visibility.Collapsed : Visibility.Visible;
            hero.ColumnDefinitions[1].Width = ev.NewSize.Width < 620 ? new(0) : new(.92, GridUnitType.Star); };
        body.Children.Add(hero);

        var actions = new Grid { ColumnSpacing = 14, RowSpacing = 10 };
        actions.ColumnDefinitions.Add(StarCol()); actions.ColumnDefinitions.Add(StarCol());
        actions.RowDefinitions.Add(AutoRow()); actions.RowDefinitions.Add(AutoRow());
        Button ActionCard(string title, string info, string glyph, Func<Task> action)
        {
            var grid = new Grid { ColumnSpacing = 14 };
            grid.ColumnDefinitions.Add(AutoCol()); grid.ColumnDefinitions.Add(StarCol()); grid.ColumnDefinitions.Add(AutoCol());
            Place(grid, new Border { Width = 42, Height = 42, Background = Brush(Tint), CornerRadius = new(11), Child = Icon(glyph, 19, Green) });
            var copy = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Label(title, 16, Ink, true));
            var description = Label(info, 12, Muted);
            description.TextWrapping = TextWrapping.Wrap; copy.Children.Add(description);
            Place(grid, copy, column: 1); Place(grid, Icon("\uE76C", 12), column: 2);
            var button = new Button { Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brush(Paper), BorderBrush = Brush(Line), BorderThickness = new(1), CornerRadius = new(10), Padding = new(18, 17, 18, 17) };
            button.Click += async (_, _) => await action(); Chrome.Name(button, title);
            return button;
        }
        Place(actions, ActionCard(L.Text("打开本地仓库"), L.Text("选择已有的 Git 仓库目录"), "\uE8E5", OpenFolderAsync));
        Place(actions, ActionCard(L.Text("克隆仓库"), L.Text("从远程地址下载到本机"), "\uE896", () => CreateAsync(true)), column: 1);
        Place(actions, ActionCard(L.Text("新建仓库"), L.Text("导入已有工程或初始化 Git"), "\uE8F4", () => CreateAsync(false)), row: 1);
        Place(actions, ActionCard(L.Text("提交统计"), L.Text("查看跨仓库的时间线、日历和提交热力图"), "\uE787", ShowDevelopmentActivityAsync), row: 1, column: 1);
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
        scroll.Content = body;
        scroll.SizeChanged += (_, args) =>
        {
            body.Width = Math.Min(args.NewSize.Width, 1180);
            body.Padding = args.NewSize.Width < 650 ? new(16, 16, 16, 24) : new(40, 30, 40, 36);
        };
        return scroll;
    }
}
