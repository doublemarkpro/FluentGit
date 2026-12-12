using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class ProfessionalPane
{
    internal static void Binary(FrameworkElement owner, GitRepository? repo = null,
        string? before = null, string? pathBefore = null, string? after = null, string? pathAfter = null)
    {
        var pane = new ProfessionalPane(owner, "hex", L.Text("十六进制对比"));
        var local = repo == null;
        var left = new TextBox { PlaceholderText = L.Text("左侧文件"), IsReadOnly = !local, MinWidth = 72,
            Text = before == null ? "" : before[..9] + "  ·  " + (pathBefore ?? "—") };
        var right = new TextBox { PlaceholderText = L.Text("右侧文件"), IsReadOnly = !local, MinWidth = 72,
            Text = after == null ? "" : after[..9] + "  ·  " + (pathAfter ?? "—") };
        Chrome.Name(left, left.PlaceholderText); Chrome.Name(right, right.PlaceholderText);
        var jump = new TextBox { PlaceholderText = L.Text("十六进制偏移"), MaxLength = 10, Width = 122 };
        Chrome.Name(jump, jump.PlaceholderText);
        var row = new TextBlock { FontFamily = H.Mono, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            IsTextSelectionEnabled = true, Margin = new(9, 5, 14, 8), Foreground = Brush(Green) };
        var text = new TextBlock { FontFamily = H.Mono, FontSize = 13, IsTextSelectionEnabled = true, Margin = new(9, 5, 14, 14) };
        var scroll = new ScrollViewer { Content = text, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var focus = new ScrollViewer { Content = row, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var body = new Grid { RowSpacing = 8 };
        H.Rows(body, H.Auto, H.Auto, H.Star());
        var changedOnly = new CheckBox { Content = L.Text("只看变化"), IsChecked = true };
        int cursor = 0;
        BinaryDifference? data = null;
        void Display(int current)
        {
            if (data is not { Rows: > 0 } result)
            {
                text.Text = row.Text = jump.Text = "";
                return;
            }
            cursor = Math.Clamp(current, 0, result.Rows - 1);
            string Offset(int line) => (line * BinaryDifference.RowBytes).ToString("X8");
            string Pair(int line) => $"{Offset(line)}   {result.Hex(line, false),-47}    {result.Hex(line, true)}";
            jump.Text = Offset(cursor);
            row.Text = Pair(cursor) + "\n           " + result.Mask(cursor) + "    " + result.Mask(cursor);
            int start = Math.Max(0, cursor - 3);
            var lines = new List<string>();
            for (int i = start; i < result.Rows && lines.Count < 64; i++)
            {
                if (changedOnly.IsChecked == true && !result.Differs(i) && i != cursor) continue;
                lines.Add((i == cursor ? "> " : result.Differs(i) ? "* " : "  ") + Pair(i));
            }
            text.Text = string.Join('\n', lines);
            scroll.ChangeView(null, 0, null, true);
        }
        void Move(bool forward)
        {
            if (data == null) return;
            Display(changedOnly.IsChecked == true ? data.Move(cursor, forward) : cursor + (forward ? 1 : -1));
        }
        var prev = IconButton(L.Text("上一处差异"), "\uE70E", (_, _) => Move(false));
        var next = IconButton(L.Text("下一处差异"), "\uE70D", (_, _) => Move(true));
        void Go()
        {
            if (data == null) return;
            var offset = jump.Text.Trim();
            if (offset.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) offset = offset[2..];
            if (int.TryParse(offset, System.Globalization.NumberStyles.HexNumber, null, out int pos) &&
                pos >= 0 && pos < Math.Max(data.LeftLength, data.RightLength)) Display(pos / BinaryDifference.RowBytes);
            else jump.Text = (cursor * BinaryDifference.RowBytes).ToString("X8");
        }
        jump.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Go(); } };
        var nav = Row(7);
        nav.Children.Add(changedOnly);
        nav.Children.Add(prev); nav.Children.Add(next);
        nav.Children.Add(jump); nav.Children.Add(IconButton(L.Text("跳转到偏移"), "\uE72A", (_, _) => Go()));
        nav.Children.Add(Label(L.Text("每行 16 字节，^ 标记差异"), 12, Muted));
        Place(body, nav);
        Place(body, H.Card(focus), 1);
        Place(body, H.Card(scroll), 2);
        changedOnly.Click += (_, _) => Display(cursor);
        void Reset()
        {
            pane.read?.Cancel();
            data = null;
            text.Text = row.Text = jump.Text = "";
            pane.Status(L.Text("按原始字节对比，支持 BIN、HEX 等文件，每个文件最多 32 MB。"));
        }
        Task Compare() => pane.LoadAsync(async token =>
        {
            data = null;
            Display(0);
            pane.Status(L.Text("正在比较…"));
            if (local && (!Path.IsPathFullyQualified(left.Text) || !Path.IsPathFullyQualified(right.Text)))
                throw new InvalidOperationException(L.Text("请先选择两个文件。"));
            Task<byte[]> Side(string revision, string? path) => path == null
                ? Task.FromResult(Array.Empty<byte>()) : repo!.BinaryBlobAsync(revision, path, token);
            BinaryDifference comparison;
            if (local) comparison = await BinaryDifference.ReadAsync(left.Text, right.Text, token);
            else
            {
                var pair = await Task.WhenAll(Side(before!, pathBefore), Side(after!, pathAfter));
                comparison = await BinaryDifference.CompareAsync(pair[0], pair[1], token);
            }
            token.ThrowIfCancellationRequested();
            data = comparison;
            pane.Status(L.Format($"左侧 {comparison.LeftLength:N0} B  ·  右侧 {comparison.RightLength:N0} B  ·  差异 {comparison.ChangedBytes:N0} 字节"));
            changedOnly.IsChecked = data.ChangedBytes > 0;
            Display(Math.Max(0, data.FirstChange / BinaryDifference.RowBytes));
        });
        Button Browse(TextBox box) => IconButton(box.PlaceholderText, "\uE8B7", async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker(pane.window.AppWindow.Id);
                picker.FileTypeFilter.Add("*");
                if (await picker.PickSingleFileAsync() is { } file) box.Text = file.Path;
            }
            catch (Exception ex) { pane.Status(ex.Message); }
        });
        if (local)
        {
            left.TextChanged += (_, _) => Reset();
            right.TextChanged += (_, _) => Reset();
            Reset();
            pane.Show(Bar(left, Browse(left), right, Browse(right), Action(L.Text("比较"), Compare, true)), body);
        }
        else
        {
            pane.Show(Bar(left, right), body);
            _ = Compare();
        }
    }

    internal static void ConvertFiles(FrameworkElement owner, GitRepository repo)
    {
        var pane = new ProfessionalPane(owner, "conversion", L.Text("批量转换编码") + " · " + Path.GetFileName(repo.Root));
        string[] codecs = ["UTF-8", "GBK", "GB2312"];
        var source = new ComboBox { ItemsSource = codecs, SelectedIndex = 1 };
        var target = new ComboBox { ItemsSource = codecs, SelectedIndex = 0 };
        Chrome.Name(source, L.Text("源编码")); Chrome.Name(target, L.Text("目标编码"));
        var list = List(L.Text("转换文件"));
        var code = new TextBlock { FontFamily = CodeTypeface.FileTree.Family, FontSize = CodeTypeface.FileTree.Size,
            IsTextSelectionEnabled = true, Margin = new(12, 9, 16, 16) };
        var scroll = new ScrollViewer { Content = code, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Enabled };
        var picker = new FileOpenPicker(pane.window.AppWindow.Id);
        picker.FileTypeFilter.Add("*");
        string[] paths = [];
        EncodingBatch? plan = null;
        var apply = new Button { Content = L.Text("转换并备份…"), IsEnabled = false, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var body = new Grid { RowSpacing = 8 };
        H.Rows(body, H.Auto, H.Star());
        var hint = Label(L.Text("仅改写工作文件，原件会保留在「丢弃记录」。目标 UTF-8 不带 BOM。请先确认预览中文正常。"), 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        Place(body, hint); Place(body, Columns(list, scroll), 1);
        void Reset()
        {
            pane.read?.Cancel();
            plan = null;
            apply.IsEnabled = false;
            list.ItemsSource = null;
            code.Text = "";
            pane.Status(paths.Length == 0 ? L.Text("请选择当前仓库中的 1 到 100 个文件。") : L.Format($"已选 {paths.Length} 个文件，请预览。"));
        }
        var pick = Action(L.Text("选择文件…"), async () =>
        {
            try
            {
                if (await picker.PickMultipleFilesAsync() is { Count: > 0 } files)
                {
                    paths = files.Select(f => f.Path).ToArray();
                    Reset();
                }
            }
            catch (Exception ex) { pane.Status(ex.Message); }
        });
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ReviewItem { Data: EncodingChange change })
            {
                code.Text = change.Preview;
                scroll.ChangeView(0, 0, null, true);
            }
        };
        source.SelectionChanged += (_, _) => Reset();
        target.SelectionChanged += (_, _) => Reset();
        var preview = Action(L.Text("预览"), async () =>
        {
            Reset();
            await pane.LoadAsync(async token =>
            {
                var result = await repo.ReviewConversionsAsync(paths, (string)source.SelectedItem, (string)target.SelectedItem, token);
                token.ThrowIfCancellationRequested();
                plan = result;
                list.ItemsSource = result.Files.Select(f => new ReviewItem { Data = f, Title = f.Path,
                    Details = $"{f.Source}   {f.Before:N0} B   →   {f.Target}   {f.After:N0} B" }).ToArray();
                list.SelectedIndex = 0;
                int count = plan.Files.Count(f => f.OriginalHash != f.OutputHash);
                pane.Status(L.Format($"将改写 {count} 个文件，其余内容保持原样。"));
                apply.IsEnabled = count > 0;
            });
        });
        Reset();
        var controls = Bar(pick, source, Label("→"), target, preview, apply);
        apply.Click += async (_, _) =>
        {
            if (plan == null) return;
            var selected = plan;
            var dialog = new ContentDialog { XamlRoot = pane.root.XamlRoot, RequestedTheme = pane.root.ActualTheme,
                Title = L.Text("转换并备份？"), Content = hint.Text, PrimaryButtonText = L.Text("确认转换"),
                CloseButtonText = L.Text("取消"), DefaultButton = ContentDialogButton.Close };
            try
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || selected != plan) return;
                foreach (var ctl in controls.Children.OfType<Control>()) ctl.IsEnabled = false;
                await pane.LoadAsync(async token =>
                {
                    await repo.ApplyConversionsAsync(selected, token);
                    pane.Status(L.Text("转换完成。可在「本地更改」检查差异或恢复原件。"));
                });
            }
            catch (Exception ex) { pane.Status(ex.Message); }
            finally
            {
                foreach (var ctl in controls.Children.OfType<Control>()) ctl.IsEnabled = true;
                plan = null; apply.IsEnabled = false;
            }
        };
        pane.Show(controls, body);
    }
}
