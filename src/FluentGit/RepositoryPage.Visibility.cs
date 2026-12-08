using FluentGit.Core;
using Microsoft.UI.Xaml.Controls;

namespace FluentGit;

internal sealed partial class RepositoryPage
{
    private void AddGraphVisibilityItem(MenuFlyout menu, string fullRef)
    {
        var item = new MenuFlyoutItem { Text = L.Text("在提交图中隐藏"), IsEnabled = false };
        var visible = true;
        menu.Items.Add(item);
        menu.Opening += async (_, _) =>
        {
            item.IsEnabled = false;
            try
            {
                var rules = await Repository.HiddenGraphRefsAsync();
                visible = !GitRepository.IsGraphRefHidden(fullRef, rules);
                var fromGroup = !visible && rules.Any(r => r != fullRef && r.EndsWith('/') && fullRef.StartsWith(r, StringComparison.Ordinal));
                item.Text = fromGroup ? L.Text("随整个远程隐藏") : visible ? L.Text("在提交图中隐藏") : L.Text("在提交图中显示");
                item.IsEnabled = !fromGroup;
            }
            catch (Exception ex) { item.Text = ex.Message; }
        };
        item.Click += async (_, _) => await window.RunAsync(L.Text("更新引用筛选"), async () =>
        {
            await Repository.SetGraphVisibilityAsync(new Dictionary<string, bool> { [fullRef] = !visible });
            if (view != "history") return;
            if (visible && (revision == fullRef || fullRef.EndsWith('/') && revision?.StartsWith(fullRef, StringComparison.Ordinal) == true))
                revision = null;
            UpdateSidebarSelection();
            await LoadViewAsync();
        });
    }
}
