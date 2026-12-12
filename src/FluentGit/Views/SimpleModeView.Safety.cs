using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private static string GroupTitle(SimpleGroup group) => group switch
    {
        SimpleGroup.Source => L.Text("源代码"),
        SimpleGroup.Header => L.Text("头文件"),
        SimpleGroup.Configuration => L.Text("工程与配置"),
        SimpleGroup.Documentation => L.Text("文档"),
        SimpleGroup.Build => L.Text("编译产物与固件"),
        _ => L.Text("其他文件")
    };

    private async Task<bool> ConfirmSaveAsync(SimpleSaveReview review, string note, string branch, string? target)
    {
        var files = review.Files;
        int risks = files.Count(f => f.Warning != null);
        var panel = DialogBody(branch + "  ·  " + note);
        panel.Width = Math.Clamp(XamlRoot.Size.Width - 145, 320, 610);
        panel.Children.Add(Label(L.Format($"将保存 {files.Count} 个文件，另有 {review.Skipped} 项改动留在本机。"), 14, Ink, true));
        if (risks > 0) panel.Children.Add(Label(L.Format($"请核对排在前面的 {risks} 个文件。"), 13, Muted));
        string Describe(SimpleSaveFile item)
        {
            var file = item.File;
            string action = (file.Staged ? file.IndexStatus : file.WorkTreeStatus) switch
            {
                'A' or '?' => L.Text("新增"),
                'R' => L.Text("已重命名"),
                'D' => L.Text("已删除"),
                _ => L.Text("已修改")
            };
            var status = item.Warning == null ? action : item.Warning == action ? "⚠ " + action : "⚠ " + item.Warning + "  ·  " + action;
            var name = file.OriginalPath == null ? file.Path : file.OriginalPath + " → " + file.Path;
            return status + "  ·  " + GroupTitle(item.Group) + "  ·  " + name + $"   ({item.Bytes:N0} B)";
        }
        var lines = SummaryList(files.OrderByDescending(f => f.Warning != null).ThenBy(f => f.Group).Select(Describe));
        ScrollViewer.SetHorizontalScrollMode(lines, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(lines, ScrollBarVisibility.Auto);
        panel.Children.Add(lines);
        panel.Children.Add(Hint(target == null ? L.Text("此版本仅保存在本机。") :
            L.Format($"保存后将检查远程 {target}，上传前还会请你确认。")));
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("保存前检查"), Content = panel,
            PrimaryButtonText = risks > 0 ? L.Text("仍然保存") : L.Text("保存版本"),
            CloseButtonText = L.Text("返回改动"), DefaultButton = ContentDialogButton.Close
        };
        dialog.Resources["ContentDialogMaxWidth"] = 700d;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private Task ExplainIgnoreAsync() => window.RunAsync(L.Text("检查文件"), async () =>
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window.AppWindow.Id);
        var picked = await picker.PickSingleFileAsync();
        if (picked == null || XamlRoot == null) return;
        var reason = await repo.ExplainIgnoreAsync(Path.GetRelativePath(repo.Root, picked.Path));
        var panel = DialogBody(reason.Path);
        panel.Children.Add(Hint(reason.Tracked ? L.Text("已纳入版本。忽略规则不会停止跟踪这个文件。") :
            reason.Ignored ? L.Text("此文件已被忽略，不会出现在本次改动中。") :
            reason.Pattern != null ? L.Text("最后一条匹配规则取消了忽略。") : L.Text("没有匹配的忽略规则。")));
        if (reason.Source != null)
        {
            panel.Children.Add(new TextBlock { Text = reason.Source + "  ·  " + L.Format($"第 {reason.Line} 行") +
                "\n" + reason.Pattern, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
        await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("忽略规则"),
            Content = panel, CloseButtonText = L.Text("关闭") }.ShowAsync();
    }, true);

    private sealed record UndoItem(string Category, string Path, string Time, Func<Task<DiscardRestore>>? Review)
    {
        public override string ToString() => Category + "  " + Time + "   " + Path;
    }

    private Task UndoCenterAsync() => window.RunAsync(L.Text("撤销中心"), async () =>
    {
        var entries = new List<UndoItem>();
        foreach (var copy in await repo.DiscardHistoryAsync())
            entries.Add(new(L.Text("丢弃记录"), copy.Path, copy.Created.ToString("yyyy-MM-dd HH:mm:ss"),
                () => repo.ReviewRestoreAsync(copy)));
        foreach (var snapshot in await repo.LocalSnapshotsAsync())
            foreach (var path in snapshot.Paths)
                entries.Add(new(L.Text("本地快照"), path, snapshot.Created.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    () => repo.ReviewSnapshotFileAsync(snapshot, path)));
        entries.Sort((a, b) => string.CompareOrdinal(b.Time, a.Time));
        foreach (var rule in repo.LocalIgnoreRules()) entries.Add(new(L.Text("本机忽略规则"), rule, "", null));
        if (XamlRoot == null) return;
        var panel = DialogBody(entries.Count == 0 ? L.Text("还没有可恢复的文件或本机忽略规则。") :
            L.Text("选择一个文件对照恢复前后的内容，或撤销一条本机忽略规则。版本记录与远程仓库保持不变。"));
        panel.Width = Math.Clamp(XamlRoot.Size.Width - 140, 320, 640);
        var list = new ListView { MaxHeight = Math.Clamp(XamlRoot.Size.Height - 345, 120, 380) };
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = L.Text("撤销中心"),
            Content = panel, CloseButtonText = L.Text("关闭"), DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false };
        dialog.Resources["ContentDialogMaxWidth"] = 720d;
        var matches = entries.ToArray();
        if (entries.Count > 0)
        {
            var search = new TextBox { PlaceholderText = L.Text("按路径或来源筛选") };
            Chrome.Name(search, search.PlaceholderText);
            panel.Children.Add(search);
            panel.Children.Add(list);
            dialog.PrimaryButtonText = L.Text("查看详情");
            list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
            list.ItemsSource = matches.Select(item => item.ToString()).ToArray();
            search.TextChanged += (_, _) =>
            {
                list.SelectedIndex = -1;
                matches = entries.Where(item => item.ToString().Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
                list.ItemsSource = matches.Select(item => item.ToString()).ToArray();
            };
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedIndex < 0) return;
        var selectedItem = matches[list.SelectedIndex];
        if (selectedItem.Review == null)
        {
            if (await window.DialogAsync(L.Text("取消忽略"), selectedItem.Path + "\n\n" +
                L.Text("将移除这条本机规则，文件仍保留在磁盘上。"), L.Text("取消忽略")))
                await mutate(L.Text("取消忽略"), () => repo.RestoreLocalRuleAsync(selectedItem.Path));
            return;
        }
        var review = await selectedItem.Review();
        if (await ConfirmFileAsync(XamlRoot, ActualTheme, review, selectedItem.Category + "  " + selectedItem.Time))
            await mutate(L.Text("恢复文件"), () => repo.RestoreDiscardAsync(review));
    }, true);
}
