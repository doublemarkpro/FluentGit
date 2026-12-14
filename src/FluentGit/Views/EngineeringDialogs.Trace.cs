using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed partial class EngineeringDialogs
{
    internal async Task MigrationAsync(GitRepository repo)
    {
        dialog.Title = L.Text("备份与迁移固件库");
        dialog.PrimaryButtonText = "";
        fields.Children.Add(Wrapped(repo.Root, 13, Ink));
        fields.Children.Add(Wrapped(L.Text("备份当前仓库的全部固件目录并校验。恢复时先把备份放在长期保存的位置，再选择该目录。")));
        fields.Children.Add(Wrapped(L.Text("恢复会校验提交、标签和文件，重新关联相同归档，不删除原文件。")));
        fields.Children.Add(Button(L.Text("备份到目录…"), "\uE74E", async (_, _) =>
            await RunAsync("", async token =>
            {
                if (await window.PickFolderAsync() is not string path) return;
                var output = await catalog.BackupAsync(repo, path, token);
                ShowResult(L.Text("备份完成") + "\n" + output, output);
            })));
        fields.Children.Add(Button(L.Text("从目录恢复…"), "\uE8B7", async (_, _) =>
            await RunAsync("", async token =>
            {
                if (await window.PickFolderAsync() is not string path) return;
                int count = await catalog.RestoreAsync(repo, path, token);
                ShowResult(L.Text("已恢复固件版本") + $"  ·  {count}");
            })));
        await dialog.ShowAsync();
    }

    private sealed class CandidateRow(FirmwareCandidate candidate)
    {
        public FirmwareCandidate Candidate => candidate;
        public string Commit = candidate.Commit ?? "";
        public string Version = candidate.Version;
        public bool Selected, Imported;
    }

    internal async Task BatchAsync(GitRepository repo)
    {
        dialog.Title = L.Text("批量导入历史固件");
        dialog.PrimaryButtonText = "";
        var source = new TextBox { IsReadOnly = true };
        var dest = new TextBox { IsReadOnly = true };
        var hardware = new TextBox { PlaceholderText = L.Text("硬件型号（可选）"), MaxLength = 160 };
        var results = new StackPanel { Spacing = 7, Margin = new(0, 0, 16, 0) };
        var scroll = new ScrollViewer { Content = results, MaxHeight = Math.Clamp(root.Size.Height * .35, 140, 380) };
        var candidates = new List<CandidateRow>();
        var history = await repo.HistoryAsync(take: 100, includeStashes: false);
        const int size = 12;
        int page = 0;
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        var range = Label("", 12, Muted);
        Button previous = null!, next = null!;
        previous = IconButton(L.Text("上一页"), "\uE76B", (_, _) => { page--; Render(); });
        next = IconButton(L.Text("下一页"), "\uE76C", (_, _) => { page++; Render(); });
        var select = new Button { Content = L.Text("勾选已有候选项") };
        select.Click += (_, _) =>
        {
            foreach (var row in candidates) row.Selected = !row.Imported && row.Commit.Length > 0 && row.Version.Length > 0;
            Render();
        };
        navigation.Children.Add(select);
        navigation.Children.Add(previous);
        navigation.Children.Add(next);
        navigation.Children.Add(range);
        void Render()
        {
            previous.IsEnabled = page > 0;
            next.IsEnabled = (page + 1) * size < candidates.Count;
            range.Text = candidates.Count == 0 ? "0" : $"{page * size + 1}–{Math.Min((page + 1) * size, candidates.Count)} / {candidates.Count}";
            results.Children.Clear();
            foreach (var row in candidates.Skip(page * size).Take(size))
            {
                var item = row.Candidate;
                var path = Path.GetRelativePath(source.Text, item.Files[0]);
                var extensions = string.Join("  ", item.Files.Select(Path.GetExtension));
                var check = new CheckBox { Content = Wrapped($"{Path.ChangeExtension(path, null)}   ·   {extensions}   ·   " +
                    (row.Imported ? L.Text("已导入") : item.Evidence), 13, Ink), IsChecked = row.Selected, IsEnabled = !row.Imported };
                check.Click += (_, _) => row.Selected = check.IsChecked == true;
                ToolTipService.SetToolTip(check, string.Join("\n", item.Files));
                results.Children.Add(check);
                if (row.Imported) continue;
                var detail = new Grid { ColumnSpacing = 6 };
                detail.ColumnDefinitions.Add(new ColumnDefinition { Width = new(128) });
                detail.ColumnDefinitions.Add(StarCol()); detail.ColumnDefinitions.Add(AutoCol());
                var version = new TextBox { Text = row.Version, PlaceholderText = L.Text("版本标签"), MaxLength = 160 };
                var hash = new TextBox { Text = row.Commit, PlaceholderText = L.Text("完整提交哈希") };
                version.TextChanged += (_, _) => row.Version = version.Text.Trim();
                hash.TextChanged += (_, _) => row.Commit = hash.Text.Trim().ToLowerInvariant();
                var pick = new ComboBox { Width = 102, PlaceholderText = L.Text("选择提交"),
                    ItemsSource = history.Select(c => $"{c.ShortHash} · {c.Subject}").ToArray() };
                pick.SelectionChanged += (_, _) =>
                {
                    if (pick.SelectedIndex >= 0) hash.Text = history[pick.SelectedIndex].Hash;
                };
                Place(detail, version); Place(detail, hash, column: 1); Place(detail, pick, column: 2);
                results.Children.Add(detail);
            }
            scroll.ChangeView(null, 0, null, true);
        }

        fields.Children.Add(Wrapped(L.Text("按目录和文件主名分组。哈希与标签只提供候选，请核对版本及提交后勾选。原文件保持不变。")));
        fields.Children.Add(Pick(source, L.Text("选择历史固件目录"), async () =>
        {
            var folder = await window.PickFolderAsync();
            if (folder == null) return null;
            source.Text = folder;
            candidates.Clear();
            page = 0;
            Render();
            await RunAsync(L.Text("正在扫描…"), async token =>
            {
                var progressText = new Progress<string>(s => { if (running != null) message.Text = s; });
                var found = await catalog.ScanAsync(repo, folder, progressText, token);
                candidates.AddRange(found.Select(c => new CandidateRow(c)));
                Render();
                ShowResult(found.Count == 0 ? L.Text("没有匹配的固件记录。") : "");
            });
            return folder;
        }));
        fields.Children.Add(Pick(dest, L.Text("选择输出目录"), window.PickFolderAsync));
        fields.Children.Add(hardware);
        fields.Children.Add(navigation);
        fields.Children.Add(scroll);
        fields.Children.Add(Button(L.Text("归档勾选的固件"), "\uE74E", async (_, _) =>
            await RunAsync("", async token =>
            {
                var selected = candidates.Where(c => c.Selected && !c.Imported).ToArray();
                if (selected.Length == 0 || dest.Text.Length == 0)
                    throw new InvalidOperationException(L.Text("请选择固件及输出目录。"));
                if (selected.Any(row => row.Commit.Length is not (40 or 64) || !row.Commit.All(Uri.IsHexDigit)))
                    throw new InvalidOperationException(L.Text("请在当前仓库中选择有效的源码提交。"));
                var groups = selected.GroupBy(r => (r.Commit, r.Version)).Select(g =>
                    (g.Key.Commit, g.Key.Version, Files: g.SelectMany(row => row.Candidate.Files).ToArray(), Rows: g.ToArray())).ToArray();
                foreach (var group in groups)
                    await repo.CheckEngineeringReleaseAsync(new(group.Commit), group.Version, group.Files, dest.Text, false, token);
                try
                {
                    foreach (var group in groups)
                    {
                        var package = await repo.ExportFirmwareAsync(group.Commit, group.Version, hardware.Text.Trim(),
                            group.Files, dest.Text, token);
                        await catalog.ImportAsync(repo, package.DirectoryPath, token);
                        foreach (var row in group.Rows) { row.Imported = true; row.Selected = false; }
                    }
                    ShowResult(L.Text("已导入") + $"  ·  {selected.Length}", dest.Text);
                }
                finally { Render(); }
            }), true));
        Render();
        await dialog.ShowAsync();
    }
}
