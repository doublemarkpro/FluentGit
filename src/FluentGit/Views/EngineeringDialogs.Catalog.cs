using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;

namespace FluentGit.Views;

internal sealed partial class EngineeringDialogs
{
    private sealed record Row(EngineeringEntry Entry)
    {
        public override string ToString() => Entry.Manifest.Project + "   " + Entry.Manifest.Version + "\n" +
            Entry.Manifest.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd") + "   " + Entry.Manifest.Target;
    }

    internal async Task<EngineeringEntry?> CatalogAsync(GitRepository? current)
    {
        var query = new TextBox { PlaceholderText = L.Text("搜索工程、版本、硬件型号、提交或文件") };
        Name(query, query.PlaceholderText);
        var digest = Wrapped("", 12, Ink);
        digest.IsTextSelectionEnabled = true;
        digest.Visibility = Visibility.Collapsed;
        var toolbar = new Grid { ColumnSpacing = 6 };
        toolbar.ColumnDefinitions.Add(StarCol()); toolbar.ColumnDefinitions.Add(AutoCol());
        toolbar.ColumnDefinitions.Add(AutoCol());
        var import = new Button { Content = L.Text("导入目录") };
        var locate = new Button { Content = L.Text("反查文件") };
        Place(toolbar, query);
        Place(toolbar, locate, column: 1);
        Place(toolbar, import, column: 2);

        body.Width = Math.Clamp(root.Size.Width - 132, 320, 810);
        dialog.Resources["ContentDialogMaxWidth"] = 895d;
        var layout = new Grid { ColumnSpacing = 12, Height = Math.Clamp(root.Size.Height - 420, 190, 418) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new(Math.Clamp(body.Width * .33, 135, 285)) });
        layout.ColumnDefinitions.Add(StarCol());
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        Name(list, L.Text("固件版本库"));
        var details = new StackPanel { Spacing = 6, Padding = new(7, 3, 16, 6) };
        Place(layout, list);
        var preview = new ScrollViewer { Content = details };
        Place(layout, preview, column: 1);
        var bar = Chrome.Row(6);
        var verify = new Button { Content = L.Text("重新校验") };
        var open = new Button { Content = L.Text("打开目录") };
        var remove = new Button { Content = L.Text("移除记录") };
        bar.Children.Add(verify); bar.Children.Add(open); bar.Children.Add(remove);
        fields.Children.Add(Wrapped(L.Text("本机索引保留上次校验的结果。文件反查按 SHA256 精确匹配，不依赖文件名。")));
        fields.Children.Add(toolbar);
        fields.Children.Add(digest);
        fields.Children.Add(layout);
        fields.Children.Add(bar);
        dialog.Title = L.Text("固件版本库");
        dialog.PrimaryButtonText = L.Text("定位源码提交");
        var entries = await catalog.EntriesAsync();
        EngineeringEntry? Selected() => (list.SelectedItem as Row)?.Entry;
        string? sha = null;
        void Render()
        {
            preview.ChangeView(null, 0, null, true);
            details.Children.Clear();
            var entry = Selected();
            dialog.IsPrimaryButtonEnabled = open.IsEnabled = remove.IsEnabled = verify.IsEnabled = entry != null;
            if (entry == null)
            {
                details.Children.Add(Wrapped(entries.Count == 0 ? L.Text("导入已校验的发布目录，或从「固件发布」生成一个版本。")
                    : L.Text("没有匹配的固件记录。")));
                return;
            }
            void Detail(string text, bool bold = false)
            {
                var line = Wrapped(text, bold ? 14 : 12, bold ? Ink : Muted);
                line.IsTextSelectionEnabled = true;
                if (bold) line.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                details.Children.Add(line);
            }
            Detail(entry.Manifest.Project + "  ·  " + entry.Manifest.Version, true);
            if (entry.Manifest.Target.Length > 0) Detail(L.Text("硬件型号") + "  " + entry.Manifest.Target);
            Detail(EngineeringCatalog.Origin(entry.Manifest));
            Detail(entry.Manifest.Commit);
            Detail(L.Text("上次校验") + "  " + entry.VerifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            Detail(entry.Package.DirectoryPath);
            Detail(entry.Root);
            foreach (var map in entry.Memory)
            {
                Detail(map.MapFile + "  ·  " + map.Format + "  ·  " + L.Text("内存占用估算"), true);
                var history = entry.Trend(entries, map).Take(12).ToArray();
                foreach (var (item, usage) in history)
                {
                    var mark = item == entry ? "● " : "";
                    Detail($"{mark}{item.Manifest.Version}   Flash {usage.Flash:N0} B   RAM {usage.Ram:N0} B");
                }
            }
            if (entry.Memory.Length == 0 && entry.Manifest.Artifacts.Any(a => a.Name.EndsWith(".map", StringComparison.OrdinalIgnoreCase)))
                Detail(L.Text("此 MAP 文件没有可识别的内存用量摘要。"));
            Detail(L.Text("编译产物与 SHA256"), true);
            foreach (var artifact in entry.Manifest.Artifacts)
            {
                var mark = artifact.Sha256 == sha ? "✓ " : "";
                Detail($"{mark}{artifact.Name}  ·  {artifact.Bytes:N0} B");
                Detail(artifact.Sha256);
            }
        }
        void Refresh(EngineeringEntry? preferred = null)
        {
            var filtered = entries.Where(e => e.Matches(query.Text) && (sha == null || e.MatchesSha(sha).Any()))
                .Select(e => new Row(e)).ToArray();
            list.ItemsSource = filtered;
            if (filtered.Length > 0) list.SelectedIndex = Math.Max(0, Array.FindIndex(filtered, row =>
                row.Entry.Package.DirectoryPath == preferred?.Package.DirectoryPath));
            Render();
        }
        void ClearDigest()
        {
            sha = null;
            digest.Visibility = Visibility.Collapsed;
        }
        query.TextChanged += (_, _) =>
        {
            if (sha != null && query.Text != sha) ClearDigest();
            Refresh();
        };
        list.SelectionChanged += (_, _) => Render();
        locate.Click += async (_, _) =>
        {
            try
            {
                if (await PickFileAsync("firmware-sha") is not string path || closed) return;
                await RunAsync(L.Text("正在计算文件 SHA256…"), async token =>
                {
                    sha = await EngineeringCatalog.FileDigestAsync(path, token);
                    digest.Text = Path.GetFileName(path) + "  ·  SHA256  " + sha;
                    digest.Visibility = Visibility.Visible;
                    query.Text = sha;
                    ShowResult("");
                });
                Refresh();
            }
            catch (Exception ex) { ShowResult(ex.Message); }
        };
        async Task ImportAsync(string directory, string? knownRoot = null)
        {
            EngineeringEntry? imported = null;
            await RunAsync(L.Text("正在校验目录和源码版本…"), async token =>
            {
                var repo = knownRoot == null ? current! : await GitRepository.OpenAsync(knownRoot, token);
                if (knownRoot != null && !repo.Root.Equals(knownRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L.Text("此目录已不是仓库根目录。"));
                imported = await catalog.ImportAsync(repo, directory, token);
                entries = await catalog.EntriesAsync(token);
                ClearDigest();
                query.Text = "";
                ShowResult(L.Text("固件目录校验通过"));
            });
            if (imported != null) Refresh(imported);
        }
        import.Click += async (_, _) =>
        {
            try
            {
                string? repoRoot = null;
                if (current == null)
                {
                    ShowResult(L.Text("请先选择源码仓库目录，再选择固件发布目录。"));
                    if (await window.PickFolderAsync() is not string folder || closed) return;
                    repoRoot = folder;
                }
                if (await window.PickFolderAsync() is string dir && !closed) await ImportAsync(dir, repoRoot);
            }
            catch (Exception ex) { ShowResult(ex.Message); }
        };
        verify.Click += async (_, _) =>
        {
            if (Selected() is { } entry) await ImportAsync(entry.Package.DirectoryPath, entry.Root);
        };
        open.Click += async (_, _) =>
        {
            if (Selected() is { } entry) await RunAsync("", async _ => await LaunchAsync(entry.Package.DirectoryPath));
        };
        remove.Click += async (_, _) =>
        {
            if (Selected() is not { } entry) return;
            await RunAsync("", async token =>
            {
                catalog.Forget(entry);
                entries = await catalog.EntriesAsync(token);
                ShowResult(L.Text("已移除本机记录，发布目录及产物仍保留。"));
            });
            Refresh();
        };
        Refresh();
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? Selected() : null;

    }
}
