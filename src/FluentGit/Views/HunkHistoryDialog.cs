using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal static class HunkHistoryDialog
{
    internal static async Task ShowAsync(XamlRoot root, GitRepository repo, GitLineRange? range, string? emptyReason = null)
    {
        if (range == null)
        {
            await new ContentDialog { XamlRoot = root, Title = L.Text("行与区块历史"), Content = emptyReason ?? L.Text("所选行尚无已提交版本。"),
                CloseButtonText = L.Text("关闭") }.ShowAsync();
            return;
        }
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var panel = new Grid { Width = Math.Clamp(root.Size.Width - 110, 240, 880),
            Height = Math.Clamp(root.Size.Height - 220, 200, 550), RowSpacing = 8 };
        Rows(panel, Auto, Auto, Star());
        var source = Text(L.Format($"{range.Path}   ·   第 {range.Start}–{range.End} 行   ·   {range.Revision[..Math.Min(9, range.Revision.Length)]}"), 13, true);
        ToolTipService.SetToolTip(source, range.Path);
        Put(panel, source);
        var status = Text(L.Text("正在追踪提交…"), 12, foreground: Muted);
        status.TextWrapping = TextWrapping.Wrap;
        Put(panel, status, row: 1);
        var body = Grid(Star(.34), Star(.66));
        var commits = new ListView { SelectionMode = ListViewSelectionMode.Single };
        var diff = List(DiffTemplate(false), selectable: false);
        EnableInlineHighlights(diff);
        IReadOnlyList<GitLineHistoryEntry> entries = [];
        commits.SelectionChanged += (_, _) =>
        {
            if (commits.SelectedIndex < 0 || commits.SelectedIndex >= entries.Count) return;
            var item = entries[commits.SelectedIndex];
            status.Text = L.Format($"{item.Author}   ·   {item.Date.ToLocalTime():yyyy-MM-dd HH:mm}   ·   {entries.Count} 条提交");
            diff.ItemsSource = HistoryDiff.Parse(item.Patch, false);
        };
        Put(body, new Border { Child = commits, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Stroke });
        Put(body, diff, col: 1);
        Put(panel, Card(body), row: 2);
        var dialog = new ContentDialog { Title = L.Text("行与区块历史"), XamlRoot = root, Content = panel, CloseButtonText = L.Text("关闭") };
        dialog.Resources["ContentDialogMaxWidth"] = panel.Width + 64;
        dialog.Opened += async (_, _) =>
        {
            try
            {
                entries = await repo.LineHistoryAsync(range, token);
                token.ThrowIfCancellationRequested();
                commits.ItemsSource = entries.Select(e => e.Hash[..9] + "   " + e.Subject).ToList();
                if (entries.Count > 0) commits.SelectedIndex = 0;
                else status.Text = L.Text("未找到影响此范围的提交");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = ex.Message; }
        };
        try { await dialog.ShowAsync(); } finally { lifetime.Cancel(); }
    }
}
