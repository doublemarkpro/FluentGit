using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private sealed record MapChoice(string Label, string? Path = null, string? Sha = null, LocalMap? Local = null, EngineeringEntry? Entry = null)
    {
        public override string ToString() => Label;
    }

    internal Task MemoryAnalysisAsync() => current?.ShowAsync("memory") ?? Task.CompletedTask;

    internal async Task<FrameworkElement> MemoryPageAsync(GitRepository repository)
    {
        string root = repository.Root;
        var request = new CancellationTokenSource();
        var localMaps = repository.IsBare ? [] : await EngineeringFiles.MapsAsync(root);
        var budget = await MemoryBudget.ReadAsync(ClientSettings.Folder, root);
        var versions = await new EngineeringCatalog(ClientSettings.Folder).EntriesAsync();
        var detected = localMaps.Select(m => new MapChoice(
            $"{(m.Project == null ? "" : "IAR · ")}{Path.GetRelativePath(root, m.Path)}  ·  {m.Modified:yyyy-MM-dd HH:mm}", m.Path, Local: m));
        var choices = detected.Concat(versions.Where(v => v.Root.Equals(root, StringComparison.OrdinalIgnoreCase))
            .SelectMany(v => v.Manifest.Artifacts.Where(a => a.Name.EndsWith(".map", StringComparison.OrdinalIgnoreCase) &&
                a.Name == Path.GetFileName(a.Name) && !a.Name.Contains(':')).Select(a =>
                new MapChoice($"{v.Manifest.Version} · {v.Manifest.Target} · {a.Name}",
                    Path.Combine(v.Package.DirectoryPath, a.Name), a.Sha256, Entry: v)))).ToArray();
        var content = new StackPanel { Margin = new(16, 8, 24, 12), Spacing = 9 };
        var page = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        page.Unloaded += (_, _) => request.Cancel();
        page.Loaded += (_, _) =>
        {
            if (request.IsCancellationRequested) { request.Dispose(); request = new(); }
        };
        static TextBlock Wrapped(string text)
        {
            var value = Label(text, 12, Muted);
            value.TextWrapping = TextWrapping.Wrap;
            value.TextTrimming = TextTrimming.None;
            return value;
        }
        static Grid Columns(params bool[] auto)
        {
            var row = new Grid { ColumnSpacing = 8 };
            foreach (var value in auto) row.ColumnDefinitions.Add(value ? AutoCol() : StarCol());
            return row;
        }
        var heading = Columns(false, true);
        Place(heading, Label(L.Text("内存分析"), 18, Ink, true));
        Place(heading, Button(L.Text("重新扫描"), "\uE72C", async (_, _) => await MemoryAnalysisAsync()), column: 1);
        content.Children.Add(heading);
        var inputs = new StackPanel { Spacing = 6 };
        var selectors = new ContentControl { Content = inputs, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        content.Children.Add(selectors);
        var messageBox = Wrapped("");
        var analyze = new Button { Content = L.Text("分析 MAP"), IsEnabled = false };
        var progressBar = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var analysis = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var warning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning, Title = L.Text("超出内存预算") };
        var statusText = Wrapped("");
        var totals = Wrapped("");
        ComboBox Selector(string title, bool optional)
        {
            var row = Columns(true, false, true);
            var name = Label(title, 13);
            name.MinWidth = 70;
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = L.Text("选择版本或浏览文件") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(combo, title);
            if (optional) combo.Items.Add(new MapChoice(L.Text("不使用基准版本")));
            foreach (var item in choices) combo.Items.Add(item);
            if (optional) combo.SelectedIndex = 0;
            var browse = new Button { Content = L.Text("浏览…") };
            browse.Click += async (_, _) =>
            {
                try
                {
                    var path = await ChooseTransferAsync(".map", false, "MAP");
                    if (path == null || request.IsCancellationRequested) return;
                    var item = new MapChoice(Path.GetFileName(path), path);
                    combo.Items.Add(item);
                    combo.SelectedItem = item;
                }
                catch (Exception ex) { messageBox.Text = ex.Message; }
            };
            Place(row, name); Place(row, combo, column: 1); Place(row, browse, column: 2);
            inputs.Children.Add(row);
            return combo;
        }
        var from = Selector(L.Text("基准版本"), true);
        var to = Selector(L.Text("目标版本"), false);
        if (choices.Length > 0) to.SelectedIndex = 0;
        var limits = Columns(false, false, false, true);
        NumberBox Limit(string name, long value) => new()
        {
            Header = name, Minimum = 0, Maximum = 1L << 42, Value = value, SmallChange = 1024, LargeChange = 65536,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var flash = Limit(L.Text("Flash 上限 (B)"), budget.Flash);
        var ram = Limit(L.Text("RAM 上限 (B)"), budget.Ram);
        var threshold = Limit(L.Text("预警比例 (%)"), budget.WarningPercent);
        threshold.Maximum = 100; threshold.SmallChange = 1; threshold.LargeChange = 5;
        var save = new Button { Content = L.Text("保存预算"), VerticalAlignment = VerticalAlignment.Bottom };
        Place(limits, flash); Place(limits, ram, column: 1); Place(limits, threshold, column: 2); Place(limits, save, column: 3);
        var settings = new StackPanel { Spacing = 6 };
        settings.Children.Add(limits);
        statusText.Text = L.Text("预算仅保存在本机，按仓库区分。填 0 关闭对应提醒。");
        settings.Children.Add(statusText);
        settings.Children.Add(Wrapped(L.Text("比例以链接容量为准，无容量时采用手填上限。0 关闭预警。")));
        content.Children.Add(new Expander { Header = L.Text("内存预算与预警"), Content = settings,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var actions = Columns(true, false);
        Place(actions, analyze); Place(actions, messageBox, column: 1);
        content.Children.Add(actions);
        content.Children.Add(progressBar);
        content.Children.Add(warning);
        content.Children.Add(analysis);
        var summary = Columns(false, false);
        analysis.Children.Add(summary);
        analysis.Children.Add(totals);
        var visual = new StackPanel { Spacing = 6 };
        var table = new StackPanel { Spacing = 4 };
        var toolbar = Columns(true, false, true, true);
        var category = new ComboBox { ItemsSource = new[] { L.Text("函数"), L.Text("模块"), L.Text("段"), L.Text("变量排行"), L.Text("内存布局"), L.Text("历史趋势") }, SelectedIndex = 0 };
        var search = new TextBox { PlaceholderText = L.Text("筛选名称") };
        var previous = new Button { Content = "‹" };
        var next = new Button { Content = "›" };
        ToolTipService.SetToolTip(previous, L.Text("上一页"));
        ToolTipService.SetToolTip(next, L.Text("下一页"));
        Place(toolbar, category); Place(toolbar, search, column: 1); Place(toolbar, previous, column: 2); Place(toolbar, next, column: 3);
        analysis.Children.Add(toolbar);
        Grid TableRow(string name, string a, string b, string change, bool header = false)
        {
            var row = new Grid { Padding = new(2, 4, 16, 4), ColumnSpacing = 6, BorderBrush = Brush(Line), BorderThickness = new(0, 0, 0, 1) };
            row.ColumnDefinitions.Add(StarCol());
            var label = Label(name, 13, Ink, header);
            ToolTipService.SetToolTip(label, name);
            Place(row, label);
            int i = 1;
            foreach (string value in new[] { a, b, change })
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(Math.Clamp(frame.ActualWidth * .085, 62, 120)) });
                var cell = Label(value, 12, i == 3 && value.StartsWith('-') ? Green : Ink, header || i == 3);
                cell.HorizontalAlignment = HorizontalAlignment.Right;
                ToolTipService.SetToolTip(cell, value);
                Place(row, cell, column: i++);
            }
            return row;
        }
        analysis.Children.Add(visual);
        analysis.Children.Add(table);
        var comparisonHeader = TableRow(L.Text("名称"), L.Text("基准 (B)"), L.Text("目标 (B)"), L.Text("变化 (B)"), true);
        table.Children.Add(comparisonHeader);
        var rows = new StackPanel();
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var range = Wrapped("");
        table.Children.Add(scroll);
        table.Children.Add(range);
        LinkerMap? baseline = null, target = null;
        MapDelta[] all = [], shown = [];
        const int pageSize = 40;
        int offset = 0;
        static string Bytes(long? count) => count?.ToString("N0") ?? "—";
        static string Signed(long value) => value.ToString("+#,0;-#,0;0");
        void Render()
        {
            rows.Children.Clear();
            bool single = baseline == null;
            comparisonHeader.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
            long? capacity = category.SelectedIndex switch
            {
                0 => target?.FlashCapacity,
                3 => target?.RamCapacity,
                _ => null
            };
            long largest = Math.Max(1, all.FirstOrDefault()?.After ?? 0);
            foreach (var item in shown.Skip(offset).Take(pageSize))
            {
                if (!single) { rows.Children.Add(TableRow(item.Name, Bytes(item.Before), Bytes(item.After), Signed(item.Change))); continue; }
                var bytes = item.After ?? 0;
                var values = item.Name.Split(" · ", 2);
                var detail = values.Length > 1 ? values[1] : "";
                if (capacity > 0) detail += $"   {(double)bytes / capacity:P2}";
                rows.Children.Add(ChartRow(values[0], detail, bytes, largest, Green));
            }
            previous.IsEnabled = offset > 0;
            next.IsEnabled = offset + pageSize < shown.Length;
            range.Text = all.Length == 0 ? L.Text("缺少此类尺寸表，无法比较。") : shown.Length == 0 ?
                L.Text("没有匹配项。") : $"{offset + 1:N0}–{Math.Min(offset + pageSize, shown.Length):N0} / {shown.Length:N0}";
            scroll.ChangeView(null, 0, null, true);
        }
        void Filter()
        {
            offset = 0;
            string term = search.Text.Trim();
            shown = term.Length == 0 ? all : all.Where(d => d.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            Render();
        }
        void SelectCategory()
        {
            if (category.SelectedIndex < 0 || target == null) return;
            bool graphical = category.SelectedIndex >= 4;
            search.Visibility = previous.Visibility = next.Visibility = table.Visibility = graphical ? Visibility.Collapsed : Visibility.Visible;
            visual.Children.Clear();
            if (graphical)
            {
                if (category.SelectedIndex == 4) DrawLayout(visual, target);
                else DrawTrend(visual, (MapChoice)to.SelectedItem, versions, root);
                return;
            }
            all = target.Compare(baseline, (MapGroup)category.SelectedIndex).ToArray();
            Filter();
        }
        void CheckBudget()
        {
            var used = target?.Totals;
            summary.Children.Clear();
            if (used != null)
            {
                Place(summary, UsageCard("Flash", used.Flash, target?.FlashCapacity, budget.Flash));
                Place(summary, UsageCard("RAM", used.Ram, target?.RamCapacity, budget.Ram), column: 1);
            }
            var over = new List<string>();
            if (budget.OverFlash(used)) over.Add($"Flash   {used!.Flash:N0} > {budget.Flash:N0} B");
            if (budget.OverRam(used)) over.Add($"RAM   {used!.Ram:N0} > {budget.Ram:N0} B");
            if (used != null && budget.WarningPercent > 0)
            {
                void Warn(string name, long count, long? capacity)
                {
                    if (capacity > 0 && 100d * count / capacity >= budget.WarningPercent)
                        over.Add($"{name}   {(double)count / capacity:P2} ≥ {budget.WarningPercent}%");
                }
                Warn("Flash", used.Flash, target?.FlashCapacity ?? budget.Flash);
                Warn("RAM", used.Ram, target?.RamCapacity ?? budget.Ram);
            }
            warning.Message = string.Join("   ·   ", over);
            warning.IsOpen = over.Count > 0;
        }
        category.SelectionChanged += (_, _) => SelectCategory();
        search.TextChanged += (_, _) => Filter();
        previous.Click += (_, _) => { offset -= pageSize; Render(); };
        next.Click += (_, _) => { offset += pageSize; Render(); };
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                var replacement = new MemoryBudget(checked((long)flash.Value), checked((long)ram.Value), checked((int)threshold.Value));
                if (flash.Value != replacement.Flash || ram.Value != replacement.Ram || threshold.Value != replacement.WarningPercent) throw new OverflowException();
                await replacement.SaveAsync(ClientSettings.Folder, root);
                budget = replacement;
                statusText.Text = L.Text("预算已保存。填 0 关闭对应提醒。");
                CheckBudget();
            }
            catch (OverflowException) { statusText.Text = L.Text("请输入非负整数。"); }
            catch (Exception ex) { statusText.Text = ex.Message; }
            finally { save.IsEnabled = true; }
        };
        void Reset()
        {
            baseline = target = null;
            warning.IsOpen = false;
            messageBox.Text = "";
            analysis.Visibility = Visibility.Collapsed;
            analyze.IsEnabled = to.SelectedItem is MapChoice;
            ToolTipService.SetToolTip(from, (from.SelectedItem as MapChoice)?.Path);
            ToolTipService.SetToolTip(to, (to.SelectedItem as MapChoice)?.Path);
        }
        from.SelectionChanged += (_, _) => Reset();
        to.SelectionChanged += (_, _) => Reset();
        async Task AnalyzeAsync()
        {
            if (to.SelectedItem is not MapChoice { Path: { } file } currentMap) return;
            Reset();
            progressBar.Visibility = Visibility.Visible;
            analyze.IsEnabled = selectors.IsEnabled = false;
            try
            {
                var token = request.Token;
                if (from.SelectedItem is MapChoice { Path: { } old } oldMap)
                    baseline = await LinkerMap.LoadAsync(old, oldMap.Sha, token);
                target = await LinkerMap.LoadAsync(file, currentMap.Sha, token);
                if (currentMap.Local != null) target.ReadProject(currentMap.Local);
                token.ThrowIfCancellationRequested();
                messageBox.Text = string.Join("   ·   ", new[] { target.Format, target.Device,
                    currentMap.Local?.Script is { } script ? Path.GetFileName(script) : null,
                    target.StackBytes > 0 ? $"CSTACK  {target.StackBytes:N0} B" : null,
                    target.LargestRamGap is long gap ? L.Text("最大连续空闲") + $"  {gap:N0} B" : null }.Where(s => !string.IsNullOrEmpty(s)));
                string Total(string label, long? a, long? b) => label + "  " + (baseline != null ? Bytes(a) + " → " : "") +
                    Bytes(b) + " B" + (a != null && b != null ? $" ({Signed(b.Value - a.Value)})" : "");
                totals.Text = Total("Flash", baseline?.Totals?.Flash, target.Totals?.Flash) + "      " +
                    Total("RAM", baseline?.Totals?.Ram, target.Totals?.Ram);
                if (target.Totals == null) totals.Text += "\n" + L.Text("目标用量未知，未检查预算。");
                if (baseline == null && target.Totals != null) totals.Text = "";
                if (target.Format.Contains("XLINK"))
                    totals.Text += (totals.Text.Length == 0 ? "" : "   ·   ") + L.Text("符号按段片大小估算，CSTACK 为预留值。");
                totals.Visibility = totals.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                CheckBudget();
                if (target.Items(MapGroup.Variables).Count > 0) category.SelectedIndex = 3;
                else if (category.SelectedIndex > 2) category.SelectedIndex = 0;
                SelectCategory();
                analysis.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { messageBox.Text = ex.Message; }
            finally { progressBar.Visibility = Visibility.Collapsed; analyze.IsEnabled = selectors.IsEnabled = true; }
        }
        analyze.Click += async (_, _) => await AnalyzeAsync();
        if (to.SelectedItem != null) await AnalyzeAsync();
        else messageBox.Text = L.Text("选择版本或浏览文件");
        return page;
    }
}
