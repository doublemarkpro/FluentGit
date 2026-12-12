using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private static readonly (string Name, string Color)[] TabPalette =
    [
        ("蓝色", "#338BD0"), ("青绿", "#139E86"), ("紫色", "#A377D4"),
        ("橙色", "#DB8132"), ("玫红", "#D65B87"), ("红色", "#D94747")
    ];

    private bool IsPinned(RepositoryPage s) => Settings.PinnedTabs.Contains(s.Repository.Root);

    private void AddTabPreferences(MenuFlyout menu, RepositoryPage s)
    {
        string root = s.Repository.Root;
        Task Set(Action edit) => RunAsync(L.Text("标签设置"), () =>
        {
            edit();
            DrawTabs();
            Settings.Save();
            return Task.CompletedTask;
        });
        var pin = Item(IsPinned(s) ? L.Text("取消固定") : L.Text("固定标签"), () => Set(() =>
        {
            if (!Settings.PinnedTabs.Remove(root)) Settings.PinnedTabs.Add(root);
        }));
        pin.Icon = Icon(IsPinned(s) ? "\uE77A" : "\uE718");
        menu.Items.Add(pin);
        var colors = new MenuFlyoutSubItem { Text = L.Text("标签颜色"), Icon = Icon("\uE790") };
        colors.Items.Add(Item(L.Text("默认"), () => Set(() => Settings.TabColors.Remove(root))));
        foreach (var (name, color) in TabPalette)
        {
            var item = Item(L.Text(name), () => Set(() => Settings.TabColors[root] = color));
            item.Icon = new FontIcon { Glyph = "\uE91F", Foreground = new SolidColorBrush(Chrome.Color(color)) };
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);
        menu.Items.Add(Item(L.Text("搜索标签…"), () => RunAsync(L.Text("搜索标签…"), FindTabAsync)));
        menu.Items.Add(new MenuFlyoutSeparator());
    }

    private Task CloseTabs(RepositoryPage keep, bool right)
    {
        int start = sessions.IndexOf(keep);
        if (start < 0) return Task.CompletedTask;
        var list = sessions.Skip(right ? start + 1 : 0)
            .Where(s => s != keep && !IsPinned(s) && !s.IsWorking).ToArray();
        // Close the active tab last to avoid activating each intermediate repository.
        foreach (var other in list.OrderBy(s => current == s)) Close(other);
        return Task.CompletedTask;
    }

    private async Task FindTabAsync()
    {
        var input = new TextBox { PlaceholderText = L.Text("按仓库名称或路径查找"), MinWidth = 310 };
        var list = new ListView { MaxHeight = 320, IsItemClickEnabled = true };
        var panel = new StackPanel { Spacing = 8, Children = { input, list } };
        var dialog = new ContentDialog
        {
            Title = L.Text("搜索标签…"), XamlRoot = frame.XamlRoot, RequestedTheme = frame.ActualTheme,
            Content = panel, PrimaryButtonText = L.Text("切换"), CloseButtonText = L.Text("取消"),
            DefaultButton = ContentDialogButton.Primary
        };
        RepositoryPage[] results = [];
        void Filter()
        {
            results = sessions.Where(s => s.Repository.Root.Contains(input.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = results.Select(s => (IsPinned(s) ? "• " : "") + TabName(s) + "\n" + s.Repository.Root).ToArray();
            dialog.IsPrimaryButtonEnabled = results.Length > 0;
            list.SelectedIndex = results.Length > 0 ? 0 : -1;
        }
        input.TextChanged += (_, _) => Filter();
        input.KeyDown += (_, e) =>
        {
            if (results.Length == 0 || e.Key is not (Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Up)) return;
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Windows.System.VirtualKey.Down ? 1 : -1), 0, results.Length - 1);
            list.ScrollIntoView(list.SelectedItem);
            e.Handled = true;
        };
        dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
        RepositoryPage? selected = null;
        list.ItemClick += (_, e) =>
        {
            int index = list.Items.IndexOf(e.ClickedItem);
            if (index >= 0) selected = results[index];
            dialog.Hide();
        };
        Filter();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedIndex >= 0)
            selected = results[list.SelectedIndex];
        if (selected != null && sessions.Contains(selected)) await ActivateAsync(selected);
    }
}
