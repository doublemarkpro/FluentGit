using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private async Task DeliverFirmwareAsync()
    {
        var catalog = new EngineeringCatalog(ClientSettings.Folder);
        var store = new DeliveryCatalog(ClientSettings.Folder);
        var repository = current?.Repository;
        var items = (await catalog.EntriesAsync()).OrderByDescending(e => e.Root == repository?.Root).ToArray();
        var records = await new BuildMatrixStore(ClientSettings.Folder).RecordsAsync();
        var panel = new StackPanel { Spacing = 10 };
        var packages = new ComboBox { Header = L.Text("固件版本库"), HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(packages);
        var summary = ProductHint("");
        panel.Children.Add(summary);
        var fields = H.Grid(H.Star(), H.Star());
        fields.ColumnSpacing = 12;
        var customer = new TextBox { Header = L.Text("客户"), MaxLength = 160 };
        var device = new TextBox { Header = L.Text("设备型号"), MaxLength = 160 };
        Place(fields, customer);
        Place(fields, device, column: 1);
        panel.Children.Add(fields);
        var date = new CalendarDatePicker { Header = L.Text("交付日期"), Date = DateTimeOffset.Now };
        panel.Children.Add(date);
        var notes = new TextBox { Header = L.Text("对外更新说明"), AcceptsReturn = true, Height = 88,
            MaxLength = 16000, TextWrapping = TextWrapping.Wrap };
        var memo = new TextBox { Header = L.Text("内部备注（仅本机）"), MaxLength = 2000 };
        panel.Children.Add(notes);
        panel.Children.Add(memo);
        var dialog = ProductDialog(L.Text("客户交付 · 1/2"), panel, L.Text("核对交付内容"));
        void Update() => dialog.IsPrimaryButtonEnabled = packages.SelectedIndex >= 0 &&
            !string.IsNullOrWhiteSpace(customer.Text) && !string.IsNullOrWhiteSpace(device.Text) &&
            !string.IsNullOrWhiteSpace(notes.Text) && date.Date != null;
        void Reload(EngineeringEntry? select = null)
        {
            packages.ItemsSource = items.Select(e => $"{e.Manifest.Project}   ·   {e.Manifest.Target}   ·   {e.Manifest.Version}   ·   {e.Manifest.Commit[..9]}").ToArray();
            if (items.Length > 0) packages.SelectedIndex = Math.Max(0, Array.FindIndex(items, e =>
                e.Package.DirectoryPath.Equals(select?.Package.DirectoryPath, StringComparison.OrdinalIgnoreCase)));
            else summary.Text = L.Text("请先从当前仓库导入已校验的固件目录，或通过工程构建生成固件包。");
            Update();
        }
        packages.SelectionChanged += (_, _) =>
        {
            if (packages.SelectedIndex < 0) { Update(); return; }
            var entry = items[packages.SelectedIndex];
            summary.Text = entry.Package.DirectoryPath;
            device.Text = entry.Manifest.Target;
            Update();
        };
        customer.TextChanged += (_, _) => Update();
        device.TextChanged += (_, _) => Update();
        notes.TextChanged += (_, _) => Update();
        date.DateChanged += (_, _) => Update();
        if (repository != null) dialog.SecondaryButtonText = L.Text("导入固件目录");
        Reload();
        while (true)
        {
            var step = await dialog.ShowAsync();
            if (step == ContentDialogResult.Secondary && repository != null)
            {
                if (await PickFolderAsync() is not string directory) continue;
                var imported = await catalog.ImportAsync(repository, directory);
                items = (await catalog.EntriesAsync()).ToArray();
                Reload(imported);
                continue;
            }
            if (step != ContentDialogResult.Primary || packages.SelectedIndex < 0 || date.Date == null) return;
            var entry = items[packages.SelectedIndex];
            var input = new DeliveryInput(customer.Text.Trim(), device.Text.Trim(), DateOnly.FromDateTime(date.Date.Value.Date),
                notes.Text.Trim(), memo.Text.Trim());
            var build = records.FirstOrDefault(b => DeliveryCatalog.Matches(entry, b));
            var review = new StackPanel { Spacing = 10 };
            var m = entry.Manifest;
            review.Children.Add(Label($"{m.Project}   ·   {m.Version}   ·   {input.Device}", 17, Ink, true));
            review.Children.Add(ProductHint($"{input.Customer}   ·   {input.Date:yyyy-MM-dd}\n{m.Commit}"));
            review.Children.Add(ProductHint(build == null ? L.Text("未找到此固件包对应的构建记录。") :
                $"{build.Hardware}   ·   {build.Configuration}   ·   {build.CompilerVersion ?? build.ToolVersion}\n{build.CompilerSha256 ?? build.ToolSha256}"));
            if (build?.LocalChanges > 0) review.Children.Add(ProductHint(L.Format($"构建时有 {build.LocalChanges} 项本机改动，提交可能无法完整重现产物。")));
            review.Children.Add(new TextBox { IsReadOnly = true, AcceptsReturn = true, Text = input.Notes,
                MaxHeight = 98, TextWrapping = TextWrapping.Wrap });
            review.Children.Add(new ListView { MaxHeight = 210, ItemsSource = m.Artifacts.Select(a =>
                $"{a.Name}   ·   {a.Bytes:N0} B\n{a.Sha256}").ToArray() });
            review.Children.Add(ProductHint(L.Text("请逐项检查文件。ZIP 包含所列全部产物、提交号、更新说明、构建摘要和校验值。客户和内部备注只写入本机记录。")));
            var confirm = ProductDialog(L.Text("客户交付 · 2/2"), review, L.Text("选择目录并生成"));
            confirm.SecondaryButtonText = L.Text("上一步");
            var choice = await confirm.ShowAsync();
            if (choice == ContentDialogResult.Secondary) continue;
            if (choice != ContentDialogResult.Primary) return;
            if (await PickFolderAsync() is not string output) continue;
            DeliveryRecord? saved = null;
            await NetworkAsync(L.Text("生成交付包"), async token =>
                saved = await store.CreateAsync(entry, input, build, output, token));
            if (saved != null && await DialogAsync(L.Text("交付包已生成"), ProductHint(saved.Folder + "\n\nSHA256\n" + saved.Sha256),
                    L.Text("打开目录"))) await Launcher.LaunchFolderPathAsync(saved.Folder);
            return;
        }
    }

    private async Task DeliveryHistoryAsync()
    {
        var history = await new DeliveryCatalog(ClientSettings.Folder).HistoryAsync();
        var panel = new StackPanel { Spacing = 10 };
        var search = new TextBox { PlaceholderText = L.Text("搜索客户、型号、项目、版本或备注") };
        var list = new ListView { MaxHeight = 260 };
        var detail = new TextBox { AcceptsReturn = true, IsReadOnly = true, Height = 175, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(search);
        panel.Children.Add(list);
        panel.Children.Add(detail);
        var dialog = ProductDialog(L.Text("客户版本记录"), panel, L.Text("校验交付包"));
        dialog.SecondaryButtonText = L.Text("打开目录");
        DeliveryRecord[] rows = [];
        void Show()
        {
            int i = list.SelectedIndex;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = i >= 0 && i < rows.Length;
            if (!dialog.IsPrimaryButtonEnabled) { detail.Text = L.Text("暂无匹配的交付记录。"); return; }
            var row = rows[i];
            detail.Text = $"{row.Commit}\n{row.Folder}\nSHA256   {row.Sha256}\n{row.Build}\n" +
                string.Join("   ·   ", row.Files) + "\n\n" + row.Input.Notes + "\n\n" +
                L.Text("内部备注（仅本机）") + "\n" + row.Input.PrivateMemo;
        }
        void Filter()
        {
            rows = history.Where(r => new[] { r.Input.Customer, r.Input.Device, r.Project, r.Version, r.Commit, r.Input.PrivateMemo }
                .Any(v => v.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
            list.ItemsSource = rows.Select(r => $"{r.Input.Date:yyyy-MM-dd}   ·   {r.Input.Customer}   ·   {r.Input.Device}   ·   {r.Project}   ·   {r.Version}").ToArray();
            list.SelectedIndex = rows.Length == 0 ? -1 : 0;
            Show();
        }
        list.SelectionChanged += (_, _) => Show();
        search.TextChanged += (_, _) => Filter();
        Filter();
        while (true)
        {
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None || list.SelectedIndex < 0) return;
            var row = rows[list.SelectedIndex];
            if (result == ContentDialogResult.Secondary)
            {
                if (Directory.Exists(row.Folder)) await Launcher.LaunchFolderPathAsync(row.Folder);
                else await NoticeAsync(L.Text("未找到交付目录"), row.Folder);
                continue;
            }
            bool valid = await DeliveryCatalog.VerifyDeliveryAsync(row);
            await NoticeAsync(valid ? L.Text("交付包校验通过") : L.Text("交付包缺失或已被修改"), row.Folder);
        }
    }
}
