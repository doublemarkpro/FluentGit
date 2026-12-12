using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.Windows.Storage.Pickers;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class ProfessionalPane
{
    internal static void CompareFirmware(FrameworkElement owner)
    {
        var pane = new ProfessionalPane(owner, "firmware-compare", L.Text("固件与十六进制对比"));
        const int width = 16, rows = 48;
        var controls = new StackPanel { Spacing = 6 };
        var page = new Grid { RowSpacing = 7 };
        H.Rows(page, H.Auto, H.Auto, H.Star());
        var address = new TextBox { Width = 116, MaxLength = 10, PlaceholderText = "08000000" };
        var index = new TextBox { Width = 96, MaxLength = 8 };
        var current = Label("", 13, Muted);
        var details = Label("", 13, Ink);
        Chrome.Name(address, L.Text("跳转到地址"));
        Chrome.Name(index, L.Text("差异区间序号"));
        var data = H.Grid(H.Auto, H.Auto, H.Auto);
        data.ColumnSpacing = 14;
        data.Padding = new(14, 9, 16, 14);
        var scroll = new ScrollViewer { Content = data, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var nav = Row(6);
        var navigation = new ScrollViewer { Content = nav, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new(0, 0, 0, 10) };
        Place(page, navigation);
        Place(page, details, 1);
        Place(page, H.Card(scroll), 2);

        FirmwareComparison? result = null;
        uint location = 0;
        int previous = -1, next = 0;
        void Reset()
        {
            pane.read?.Cancel();
            navigation.IsEnabled = false;
            result = null;
            data.Children.Clear();
            details.Text = current.Text = index.Text = address.Text = "";
            pane.Status(L.Text("每个文件最多 32 MB。BIN 偏移为起始地址，HEX 偏移加到记录地址。自动模式按扩展名识别。"));
        }

        Func<FirmwareInput> Side(string label)
        {
            var file = new TextBox { PlaceholderText = label, MinWidth = 92 };
            var format = new ComboBox { ItemsSource = new[] { L.Text("自动"), "BIN", "Intel HEX" }, SelectedIndex = 0, Width = 126 };
            var offset = new TextBox { Text = "00000000", Width = 115, MaxLength = 10 };
            Chrome.Name(file, label);
            Chrome.Name(format, label + " · " + L.Text("格式"));
            Chrome.Name(offset, label + " · " + L.Text("地址偏移"));
            var browse = IconButton(label, "\uE8B7", async (_, _) =>
            {
                try
                {
                    var picker = new FileOpenPicker(pane.window.AppWindow.Id);
                    picker.FileTypeFilter.Add("*");
                    if (await picker.PickSingleFileAsync() is { } choice && !pane.closed) file.Text = choice.Path;
                }
                catch (Exception ex) { if (!pane.closed) pane.Status(ex.Message); }
            });
            var bar = H.Grid(H.Auto, H.Star(), H.Auto, H.Auto, H.Auto, H.Auto);
            bar.ColumnSpacing = 8;
            Place(bar, Label(label, 13, Ink, true));
            Place(bar, file, column: 1);
            Place(bar, browse, column: 2);
            Place(bar, format, column: 3);
            Place(bar, Label(L.Text("地址偏移") + "  0x", 13, Muted), column: 4);
            Place(bar, offset, column: 5);
            controls.Children.Add(bar);
            file.TextChanging += (_, _) => Reset();
            offset.TextChanging += (_, _) => Reset();
            format.SelectionChanged += (_, _) => Reset();
            return () => new(file.Text.Trim().Trim('"'), (FirmwareFormat)format.SelectedIndex, FirmwareInput.ParseAddress(offset.Text));
        }
        var left = Side(L.Text("左侧文件"));
        var right = Side(L.Text("右侧文件"));
        void ToRange(int i)
        {
            if (result == null || i < 0 || i >= result.RangeCount) return;
            Display(result.RangeAt(i).Start);
        }
        var prev = IconButton(L.Text("上一处差异"), "\uE70E", (_, _) => { });
        var following = IconButton(L.Text("下一处差异"), "\uE70D", (_, _) => { });
        const int pageBytes = rows * width;
        long nextPage = 0, previousPage = 0;
        var back = IconButton(L.Text("上一页"), "\uE76B", (_, _) => { });
        var ahead = IconButton(L.Text("下一页"), "\uE76C", (_, _) => { });
        var changedOnly = new CheckBox { Content = L.Text("只看变化"), MinWidth = 0 };
        prev.Click += (_, _) => ToRange(previous);
        following.Click += (_, _) => ToRange(next);
        back.Click += (_, _) => Display(previousPage);
        ahead.Click += (_, _) => Display(nextPage);
        changedOnly.Click += (_, _) => Display(location);

        void Display(long requested)
        {
            if (result is not { } diff || diff.Left.Length + diff.Right.Length == 0) return;
            location = (uint)Math.Clamp(requested, diff.FirstAddress, diff.LastAddress);
            address.Text = location.ToString("X8");
            int position = diff.FindRange(location);
            FirmwareRange? range = position < diff.RangeCount && diff.RangeAt(position).Start <= location ? diff.RangeAt(position) : null;
            index.Text = range.HasValue ? (position + 1).ToString() : "";
            current.Text = "/ " + diff.RangeCount;
            previous = position - 1;
            next = position + (range.HasValue ? 1 : 0);
            prev.IsEnabled = previous >= 0;
            following.IsEnabled = next < diff.RangeCount;
            index.IsEnabled = diff.RangeCount > 0;
            string Byte(byte? value) => value?.ToString("X2") ?? "--";
            details.Text = $"0x{location:X8}   {Byte(diff.Left.ByteAt(location))} → {Byte(diff.Right.ByteAt(location))}    " +
                (range is { } found ? $"0x{found.Start:X8} – 0x{found.Last:X8}  ({found.Length:N0} B)" : L.Text("当前地址无差异")) +
                "    ·    " + L.Text("高亮为差异，-- 表示此地址无数据。");
            ToolTipService.SetToolTip(details, details.Text);
            data.Children.Clear();
            TextBlock Column(string title, int column)
            {
                var block = new TextBlock { FontFamily = H.Mono, FontSize = 13, LineHeight = 20,
                    IsTextSelectionEnabled = true, Foreground = Brush(Ink), VerticalAlignment = VerticalAlignment.Top };
                block.Inlines.Add(new Run { Text = title + "\n", Foreground = Brush(Muted) });
                Place(data, block, column: column);
                return block;
            }
            var addresses = Column(L.Text("地址"), 0);
            var before = Column(L.Text("左侧文件") + "   ·   " + diff.Left.Format, 1);
            var after = Column(L.Text("右侧文件") + "   ·   " + diff.Right.Format, 2);
            var red = Brush("#913C38");
            var green = Brush("#156147");
            long line = location & ~15u;
            previousPage = line - pageBytes;
            bool onlyChanges = changedOnly.IsChecked == true;
            if (onlyChanges)
            {
                previousPage = line;
                for (int i = 0; i < rows && previousPage > diff.FirstAddress; i++)
                {
                    uint target = (uint)(previousPage - 1);
                    int prior = diff.FindRange(target);
                    if (prior == diff.RangeCount || diff.RangeAt(prior).Start > target) prior--;
                    if (prior < 0) break;
                    previousPage = Math.Min(target, diff.RangeAt(prior).Last) & ~15u;
                }
            }
            back.IsEnabled = line > diff.FirstAddress && previousPage < line;
            for (int row = 0; row < rows && line <= diff.LastAddress; row++, line += width)
            {
                if (onlyChanges && row > 0)
                {
                    int find = diff.FindRange((uint)line);
                    if (find == diff.RangeCount) break;
                    line = Math.Max(line, diff.RangeAt(find).Start & ~15u);
                }
                addresses.Inlines.Add(new Run { Text = $"{line:X8}\n", Foreground = Brush(row == 0 ? Green : Muted) });
                var leftRun = new System.Text.StringBuilder();
                var rightRun = new System.Text.StringBuilder();
                bool changed = false, focused = false;
                void Flush()
                {
                    if (leftRun.Length == 0) return;
                    var weight = changed || focused ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
                    before.Inlines.Add(new Run { Text = leftRun.ToString(), Foreground = changed ? red : Brush(Ink), FontWeight = weight });
                    after.Inlines.Add(new Run { Text = rightRun.ToString(), Foreground = changed ? green : Brush(Ink), FontWeight = weight });
                    leftRun.Clear(); rightRun.Clear();
                }
                for (int j = 0; j < width; j++)
                {
                    var a = (uint)(line + j);
                    byte? x = diff.Left.ByteAt(a), y = diff.Right.ByteAt(a);
                    var separator = j == width - 1 ? "\n" : j == 7 ? "  " : " ";
                    if (changed != (x != y) || focused != (a == location)) Flush();
                    changed = x != y;
                    focused = a == location;
                    leftRun.Append(Byte(x)).Append(separator);
                    rightRun.Append(Byte(y)).Append(separator);
                }
                Flush();
            }
            nextPage = line;
            if (onlyChanges && line <= diff.LastAddress)
            {
                int find = diff.FindRange((uint)line);
                nextPage = find == diff.RangeCount ? long.MaxValue : Math.Max(line, diff.RangeAt(find).Start);
            }
            ahead.IsEnabled = nextPage <= diff.LastAddress;
            scroll.ChangeView(null, 0, null, true);
        }

        void Go()
        {
            if (result == null) return;
            try
            {
                var a = FirmwareInput.ParseAddress(address.Text);
                if (a < result.FirstAddress || a > result.LastAddress)
                    throw new InvalidDataException(L.Text("地址超出文件范围。"));
                Display(a);
            }
            catch (InvalidDataException ex) { details.Text = ex.Message; }
        }
        address.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Go(); } };
        index.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || result == null) return;
            e.Handled = true;
            if (int.TryParse(index.Text, out var i) && i >= 1 && i <= result.RangeCount) ToRange(i - 1);
            else details.Text = L.Text("请输入有效的差异区间序号，然后按回车。");
        };
        nav.Children.Add(Label(L.Text("差异区间"), 13));
        nav.Children.Add(prev); nav.Children.Add(index); nav.Children.Add(current); nav.Children.Add(following);
        nav.Children.Add(Label(L.Text("地址") + " 0x", 13));
        nav.Children.Add(address);
        nav.Children.Add(IconButton(L.Text("跳转到地址"), "\uE72A", (_, _) => Go()));
        nav.Children.Add(back); nav.Children.Add(ahead); nav.Children.Add(changedOnly);
        Task Compare()
        {
            Reset();
            return pane.LoadAsync(async token =>
            {
                pane.Status(L.Text("正在比较…"));
                var comparison = await FirmwareComparison.ReadAsync(left(), right(), token);
                token.ThrowIfCancellationRequested();
                result = comparison;
                var a = comparison.Left;
                var b = comparison.Right;
                string summary = L.Format($"左侧 {a.Length:N0} B  ·  右侧 {b.Length:N0} B  ·  差异 {comparison.ChangedBytes:N0} 字节");
                if (a.EntryPoint != null || b.EntryPoint != null)
                    summary += "   ·   " + L.Text("入口地址") + "  " + (a.EntryPoint?.ToString("X8") ?? "—") + " → " + (b.EntryPoint?.ToString("X8") ?? "—");
                pane.Status(summary);
                navigation.IsEnabled = a.Length + b.Length > 0;
                changedOnly.IsChecked = false;
                Display(comparison.RangeCount > 0 ? comparison.RangeAt(0).Start : comparison.FirstAddress);
            });
        }
        var top = H.Grid(H.Star(), H.Auto);
        top.ColumnSpacing = 10;
        Place(top, controls);
        Place(top, Action(L.Text("比较"), Compare, true), column: 1);
        Reset();
        pane.Show(top, page);
    }
}
