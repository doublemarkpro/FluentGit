using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class RepositoryPage
{
    internal const double CompactCommandWidth = 32;
    internal Grid Toolbar { get; } = new() { Background = Brush(CanvasColor) };
    private readonly ToolButton fetch = new(), pull = new(), push = new(), branch = new(), stash = new();

    private sealed class ToolButton : Button
    {
        internal string Title { get; private set; } = "";
        internal string Glyph { get; private set; } = "";
        internal Func<Task> Run { get; private set; } = () => Task.CompletedTask;
        private TextBlock caption = null!;
        private Grid face = null!;

        internal void Configure(string title, string glyph, Func<Task>? action = null)
        {
            Glyph = glyph;
            Title = title;
            Content = face = ActionContent(title, glyph);
            caption = (TextBlock)face.Children[1];
            Padding = new(8, 4, 8, 4);
            MinHeight = 32;
            BorderThickness = new(0);
            Background = Brush(CanvasColor);
            VerticalContentAlignment = VerticalAlignment.Center;
            Chrome.Name(this, title);
            ToolTipService.SetToolTip(this, title);
            IsEnabledChanged += (_, _) => face.Opacity = IsEnabled ? 1 : .45;
            if (action != null)
            {
                Run = action;
                Click += async (_, _) => await Run();
            }
        }

        internal void Rename(string label)
        {
            if (Title == label) return;
            Title = caption.Text = label;
            Chrome.Name(this, label);
            ToolTipService.SetToolTip(this, label);
        }

        internal void Compact(bool compact)
        {
            caption.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            face.ColumnSpacing = compact ? 0 : 6;
            Width = compact ? CompactCommandWidth : double.NaN;
        }
    }

    private readonly ToolButton refreshButton = new();

    internal void UpdateShortcutHints()
    {
        ToolTipService.SetToolTip(refreshButton, L.Text("重新读取本地仓库状态（F5）")
            .Replace("F5", window.Settings.Shortcuts.GetValueOrDefault("F5", "F5")));
        simple?.UpdateSearchHint();
    }

    private void BuildToolbar()
    {
        var refresh = refreshButton;
        var more = new ToolButton();
        fetch.Configure(L.Text("获取"), "\uEBD3", FetchSelectedAsync);
        pull.Configure(L.Text("拉取"), "\uE896", () => SyncAsync(false));
        push.Configure(L.Text("推送"), "\uE898", () => SyncAsync(true));
        branch.Configure(L.Text("新建分支"), BranchGlyph, NewBranchAsync);
        stash.Configure(L.Text("储藏"), "\uE7B8", StashAsync);
        refresh.Configure(L.Text("刷新"), "\uE72C", RefreshSafelyAsync);
        more.Configure(L.Text("更多"), "\uE700");
        ToolTipService.SetToolTip(fetch, L.Text("从远程下载提交并更新远程跟踪分支"));
        UpdateShortcutHints();

        var row = Row(0);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        var buttons = new[] { fetch, pull, push, branch, stash, refresh };
        foreach (var item in buttons) row.Children.Add(item);
        row.Children.Add(more);
        Place(Toolbar, row);
        var menu = new MenuFlyout();
        more.Flyout = menu;
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var item in buttons.Where(b => b.Visibility == Visibility.Collapsed))
            {
                var command = Item(item.Title, item.Run);
                command.Icon = Icon(item.Glyph);
                command.IsEnabled = item.IsEnabled;
                menu.Items.Add(command);
            }
            if (menu.Items.Count != 0) menu.Items.Add(new MenuFlyoutSeparator());
            ExtraCommands(menu);
        };

        void Fit()
        {
            double room = Toolbar.ActualWidth - more.ActualWidth;
            bool compact = room < 500 * Math.Max(1, window.Settings.InterfaceFontSize / 14);
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].Compact(compact);
                buttons[i].Visibility = room >= (i + 1) * CompactCommandWidth ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        Toolbar.SizeChanged += (_, _) => Fit();
        more.SizeChanged += (_, _) => Fit();
    }
}
