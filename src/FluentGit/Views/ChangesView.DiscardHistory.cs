using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;

namespace FluentGit.Views;

public sealed partial class DiscardRow(DiscardCopy copy)
{
    internal DiscardCopy Copy { get; } = copy;
    public string FileName => Path.GetFileName(Copy.Path);
    public string Date => Copy.Created.ToString("yyyy-MM-dd HH:mm:ss");
    public string FullPath => Copy.Path;
}

public sealed partial class ChangesView
{
    private async Task<DiscardRestore?> ShowDiscardHistoryAsync(GitRepository repo)
    {
        if (XamlRoot == null) return null;
        var body = new Grid
        {
            Width = Math.Clamp(XamlRoot.Size.Width - 124, 270, 820),
            Height = Math.Clamp(XamlRoot.Size.Height - 260, 240, 460),
            ColumnSpacing = 14, RowSpacing = 10
        };
        body.RowDefinitions.Add(AutoRow());
        body.RowDefinitions.Add(StarRow());
        body.RowDefinitions.Add(AutoRow());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new(Math.Clamp(body.Width * .32, 148, 260)) });
        body.ColumnDefinitions.Add(StarCol());
        var search = new TextBox { PlaceholderText = L.Text("搜索文件或路径") };
        Chrome.Name(search, search.PlaceholderText);
        Place(body, search);
        var list = new ListView
        {
            ItemTemplate = (DataTemplate)Resources["DiscardRow"],
            ItemContainerStyle = (Style)Resources["RowContainer"],
            SelectionMode = ListViewSelectionMode.Single
        };
        Chrome.Name(list, L.Text("丢弃记录"));
        Place(body, list, 1);
        var path = Label("", 14, Ink, true);
        Place(body, path, column: 1);
        var detail = new Grid { RowSpacing = 7 };
        detail.RowDefinitions.Add(AutoRow());
        detail.RowDefinitions.Add(StarRow());
        detail.RowDefinitions.Add(AutoRow());
        var mode = new ComboBox { ItemsSource = new[] { L.Text("恢复副本"), L.Text("当前文件") }, SelectedIndex = 0 };
        Chrome.Name(mode, L.Text("选择预览内容"));
        var caption = new Grid { ColumnSpacing = 8 };
        caption.ColumnDefinitions.Add(AutoCol());
        caption.ColumnDefinitions.Add(StarCol());
        var size = Label("", 12, Muted);
        Place(caption, mode);
        Place(caption, size, column: 1);
        Place(detail, caption);
        var code = new TextBlock
        {
            IsTextSelectionEnabled = true, FontFamily = CodeTypeface.FileTree.Family, FontSize = CodeTypeface.FileTree.Size
        };
        var scroll = new ScrollViewer
        {
            Content = code, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(10, 8, 16, 16)
        };
        Place(detail, new Border { Style = (Style)Resources["Card"], Child = scroll }, 1);
        var meta = Label("", 12, Muted);
        meta.IsTextSelectionEnabled = true;
        Place(detail, meta, 2);
        Place(body, detail, 1, 1);

        var folder = new Button { Content = ActionContent(L.Text("打开目录"), "\uE8B7") };
        Chrome.Name(folder, L.Text("打开本机恢复副本目录"));
        Place(body, folder, 2);
        var message = Label(L.Text("正在读取丢弃记录…"), 13, Muted);
        message.TextWrapping = TextWrapping.Wrap;
        Place(body, message, 2, 1);
        var dialog = new ContentDialog
        {
            Title = L.Text("丢弃记录"), Content = body, XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            PrimaryButtonText = L.Text("恢复到工作区…"), CloseButtonText = L.Text("关闭"),
            IsPrimaryButtonEnabled = false, DefaultButton = ContentDialogButton.Close
        };
        dialog.Resources["ContentDialogMaxWidth"] = 890d;
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        CancellationTokenSource? loading = null;
        DiscardRestore? review = null;
        DiscardRow[] rows = [];
        mode.IsEnabled = search.IsEnabled = false;
        folder.Click += async (_, _) =>
        {
            try { await Launcher.LaunchFolderAsync(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(repo.DiscardFolder)); }
            catch (Exception ex) { if (!token.IsCancellationRequested) message.Text = ex.Message; }
        };
        void ShowFile()
        {
            var item = mode.SelectedIndex == 1 ? review?.Current : review?.Saved;
            code.Text = item == null ? "" : item.Text == null ? L.Text("二进制文件，恢复时保留原始字节。")
                : item.Length == 0 ? L.Text("空文件") : item.Text;
            size.Text = item == null ? "" : $"{item.Length:N0} B" + (item is { Truncated: true, Text: not null }
                ? "  ·  " + L.Text("仅预览前 32 KB") : "");
            meta.Text = item == null ? "" : "SHA256  " + item.Sha256;
            ToolTipService.SetToolTip(meta, meta.Text);
            scroll.ChangeView(0, 0, null, true);
        }
        mode.SelectionChanged += (_, _) => ShowFile();
        list.SelectionChanged += async (_, _) =>
        {
            loading?.Cancel();
            review = null;
            dialog.IsPrimaryButtonEnabled = mode.IsEnabled = false;
            mode.SelectedIndex = 0;
            ShowFile();
            path.Text = "";
            if (list.SelectedItem is not DiscardRow row || token.IsCancellationRequested) return;
            path.Text = row.FullPath;
            ToolTipService.SetToolTip(path, path.Text);
            message.Text = L.Text("正在读取预览…");
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            loading = request;
            try
            {
                var result = await repo.ReviewRestoreAsync(row.Copy, request.Token);
                if (request.IsCancellationRequested || list.SelectedItem != row) return;
                review = result;
                ShowFile();
                mode.IsEnabled = result.Current != null;
                dialog.IsPrimaryButtonEnabled = !result.Identical;
                message.Text = result.Identical ? L.Text("当前文件与副本内容相同。")
                    : result.Current == null ? L.Text("工作区缺少此文件。恢复时将重新创建。")
                    : L.Text("恢复前会保留当前文件的副本。暂存区保持不变。");
            }
            catch (Exception ex) { if (!request.IsCancellationRequested) message.Text = ex.Message; }
            finally { if (loading == request) loading = null; }
        };
        void Filter()
        {
            var query = search.Text.Trim().Replace('\\', '/');
            var matches = query.Length == 0 ? rows : rows.Where(r => r.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            if (matches.Length > 0) list.SelectedIndex = 0;
            else message.Text = L.Text("未找到匹配的副本。");
        }
        search.TextChanged += (_, _) => Filter();
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var saved = await repo.DiscardHistoryAsync(token);
                if (token.IsCancellationRequested) return;
                rows = saved.Select(c => new DiscardRow(c)).ToArray();
                search.IsEnabled = true;
                Filter();
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) message.Text = ex.Message; }
        };
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary ? review : null; }
        finally { lifetime.Cancel(); }
    }
}
