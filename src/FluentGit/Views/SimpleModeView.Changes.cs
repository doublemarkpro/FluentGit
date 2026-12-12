using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private sealed record Choice(WorkingFile File, SimpleFileKind Kind, bool Enabled, DateTime LastWrite)
    {
        public string Path => File.Path;
        public char Mark => File.Staged ? File.IndexStatus : File.WorkTreeStatus;
        public bool CanIgnore => Enabled && File.IndexStatus == '?';
    }

    private readonly HashSet<string> selected = new(StringComparer.Ordinal);
    private readonly HashSet<string> known = new(StringComparer.Ordinal);
    private string? previewPath, customNote;
    private bool uploadOnSave;

    private static string Status(Choice choice)
    {
        if (choice.File.Conflict) return L.Text("存在冲突");
        if (!choice.Enabled) return L.Text("专业模式");
        if (choice.Kind == SimpleFileKind.Sensitive) return L.Text("可能含密钥");
        if (choice.Kind == SimpleFileKind.Firmware) return L.Text("固件");
        return choice.Mark switch
        {
            'A' or '?' => L.Text("新增"),
            'D' => L.Text("已删除"),
            'R' => L.Text("已重命名"),
            _ => L.Text("已修改")
        };
    }

    private static string Suggest(Choice[] files)
    {
        if (files.Length == 0) return "";
        string first = Path.GetFileName(files[0].Path);
        if (files.Length > 1) return L.Format($"更新 {first} 等 {files.Length} 个文件");
        return files[0].Mark switch
        {
            'A' or '?' => L.Format($"添加 {first}"),
            'D' => L.Format($"删除 {first}"),
            'R' => L.Format($"重命名为 {first}"),
            _ => L.Format($"更新 {first}")
        };
    }

    private async Task ShowChangesAsync(RepositorySnapshot snapshot, SimpleProject project)
    {
        int id = generation;
        // A staged removal followed by recreation can appear twice in porcelain status.
        // It needs the separate index and working tree views in professional mode.
        var files = await Task.Run(() => snapshot.Changes.GroupBy(f => f.Path).Select(group =>
        {
            var f = group.First();
            return new Choice(f, project.Classify(f.Path), group.Count() == 1 && repo.SimpleSelectable(f),
                File.GetLastWriteTimeUtc(Path.Combine(repo.Root, f.Path)));
        }).ToArray());
        if (generation != id) return;
        var available = files.Where(f => f.Enabled).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        known.IntersectWith(available);
        selected.IntersectWith(available);
        foreach (var f in files)
            if (f.Enabled && known.Add(f.Path) && f.Kind == SimpleFileKind.Project && f.Mark is not 'D' and not 'R')
                selected.Add(f.Path);

        var layout = Columns();
        var left = new Grid();
        H.Rows(left, H.Star(), H.Auto);
        var groups = new StackPanel();
        var scroll = new ScrollViewer { Content = groups, Padding = new(0, 0, 12, 0) };
        Place(left, scroll);
        var footer = Bar();
        footer.BorderThickness = new(0, 1, 0, 0);
        Place(footer, Icon("\uEA18", 15));
        var blocked = Blocked(snapshot);
        var guidance = snapshot.Changes.Any(c => c.Conflict) ? L.Text("选择冲突文件，逐项核对并合并。") :
            blocked ? L.Text("请先在专业模式中处理当前仓库状态。") :
            files.Any(f => !f.Enabled) ? L.Text("部分暂存、冲突或嵌套仓库请在专业模式处理。") : L.Text("未勾选的改动会留在工作区");
        var tip = Label(guidance, 12, Muted);
        tip.TextWrapping = TextWrapping.Wrap;
        var hints = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        if (project.Types.Count > 0)
        {
            var recognized = Label(L.Text("已识别工程") + "  ·  " + string.Join(" / ", project.Types), 12, Muted);
            ToolTipService.SetToolTip(recognized, recognized.Text);
            hints.Children.Add(recognized);
        }
        hints.Children.Add(tip);
        Place(footer, hints, column: 1);
        if (blocked)
            Place(footer, IconButton(L.Text("切换到专业模式"), "\uE8A7", async (_, _) => await ProfessionalChangesAsync()), column: 2);
        Place(left, footer, 1);
        Place(layout, H.Card(left));
        var right = new Grid { RowSpacing = 10 };
        H.Rows(right, H.Star(), H.Auto);
        var previewHost = new Border();
        Place(right, H.Card(previewHost));
        Place(layout, right, column: 1);
        body.Child = layout;

        var form = new StackPanel { Padding = new(14, 8, 14, 12), Spacing = 5 };
        var title = H.Grid(H.Star(), H.Auto);
        Place(title, Label(L.Text("版本说明"), 14, Ink, true));
        var note = new TextBox { PlaceholderText = L.Text("简述本次更改…"), Text = customNote ?? "" };
        Chrome.Name(note, L.Text("版本说明"));
        bool suggesting = false;
        // TextChanging is synchronous. TextChanged can run after the automatic fill has finished.
        note.TextChanging += (_, _) =>
        {
            if (suggesting || generation != id) return;
            customNote = note.Text;
            ScheduleDraft();
        };
        var simultaneous = new CheckBox { Content = L.Text("保存后上传"), IsEnabled = remote != null, IsChecked = uploadOnSave };
        if (remote == null) ToolTipService.SetToolTip(simultaneous, L.Text("请先添加远程仓库。"));
        var bottom = H.Grid(H.Star(), H.Auto);
        bottom.BorderBrush = Brush(Line);
        bottom.BorderThickness = new(0, 1, 0, 0);
        bottom.Padding = new(0, 9, 0, 0);
        var summary = Label("", 12, Muted);
        Place(bottom, summary);
        var save = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"], MinWidth = 118, MinHeight = 34 };
        Place(bottom, save, column: 1);
        form.Children.Add(title);
        form.Children.Add(note);
        form.Children.Add(simultaneous);
        form.Children.Add(bottom);
        Place(right, H.Card(form), 1);

        var indicators = new List<Action>();
        Choice[] Selection() => files.Where(f => selected.Contains(f.Path)).ToArray();
        void Update()
        {
            foreach (var action in indicators) action();
            if (customNote == null)
            {
                suggesting = true;
                note.Text = Suggest(Selection());
                suggesting = false;
            }
            save.Content = uploadOnSave ? L.Text("保存并上传") : L.Text("保存版本");
            save.IsEnabled = !blocked && selected.Count > 0 && !string.IsNullOrWhiteSpace(note.Text);
            summary.Text = uploadOnSave ? L.Format($"{selected.Count} 个文件 · 上传前确认") : L.Format($"{selected.Count} 个文件 · 仅保存在本机");
        }
        note.TextChanged += (_, _) => save.IsEnabled = !blocked && selected.Count > 0 && !string.IsNullOrWhiteSpace(note.Text);
        simultaneous.Click += (_, _) => { uploadOnSave = simultaneous.IsChecked == true; Update(); };
        Place(title, ActionButton(L.Text("自动填写"), "\uE790", () =>
        {
            customNote = null;
            FlushDraft(clear: true);
            Update();
            return Task.CompletedTask;
        }, true), column: 1);
        save.Click += async (_, _) => await SaveAsync(snapshot, project, Selection(), note.Text, uploadOnSave ? remote : null);

        var backgrounds = new Dictionary<string, Grid>();
        async Task Inspect(Choice choice)
        {
            if (previewPath != null && backgrounds.TryGetValue(previewPath, out var previous)) previous.Background = null;
            previewPath = choice.Path;
            if (backgrounds.TryGetValue(choice.Path, out var row)) row.Background = Brush(Tint);
            if (choice.File.Conflict)
            {
                preview?.Cancel();
                previewHost.Child = ConflictGuide(choice.File, snapshot);
                return;
            }
            if (!choice.Enabled)
            {
                preview?.Cancel();
                previewHost.Child = Hint(guidance);
                return;
            }
            Button? ignore = choice.CanIgnore ? ActionButton(L.Text("忽略"), "\uED1A", () => IgnoreAsync([choice.Path])) : null;
            await PreviewAsync(previewHost, choice.Path, token => repo.WorkingDiffAsync(choice.Path, choice.File.Staged, token), ignore);
        }

        void Group(Choice[] items, SimpleGroup category)
        {
            bool outputs = category == SimpleGroup.Build;
            string name = GroupTitle(category);
            var header = Bar();
            header.ColumnSpacing = 4;
            var all = new CheckBox { MinWidth = 0, Width = 26 };
            Chrome.Name(all, name);
            var enabled = items.Where(f => f.Enabled).ToArray();
            all.IsEnabled = enabled.Length > 0;
            Place(header, all);
            var caption = Label(name + "  " + items.Length, 13, Ink, true);
            Place(header, caption, column: 1);
            var count = Label("", 12, Muted);
            var ignorePaths = items.Where(f => f.CanIgnore && f.Kind == SimpleFileKind.Output).Select(f => f.Path).ToArray();
            if (outputs && ignorePaths.Length > 0)
                Place(header, ActionButton(L.Text("批量忽略"), "\uED1A", () => IgnoreAsync(ignorePaths), true), column: 2);
            else Place(header, count, column: 2);
            groups.Children.Add(header);
            var boxes = new Dictionary<string, CheckBox>();
            indicators.Add(() =>
            {
                int n = enabled.Count(f => selected.Contains(f.Path));
                all.IsChecked = n == 0 ? false : n == enabled.Length ? true : null;
                count.Text = L.Format($"已选 {n} 项");
                foreach (var (path, box) in boxes) box.IsChecked = selected.Contains(path);
            });
            all.Click += (_, _) =>
            {
                bool select = enabled.Any(f => !selected.Contains(f.Path));
                foreach (var f in enabled)
                    if (select) selected.Add(f.Path); else selected.Remove(f.Path);
                Update();
            };
            var list = new StackPanel { Padding = new(4, 4, 0, 4) };
            groups.Children.Add(list);
            int offset = 0;
            void Page()
            {
                foreach (var item in items.Skip(offset).Take(80))
                {
                    var row = H.Grid(H.Auto, H.Star());
                    row.Padding = new(6, 2, 0, 2);
                    row.CornerRadius = new(5);
                    row.MinHeight = 40;
                    backgrounds.Add(item.Path, row);
                    var check = new CheckBox { MinWidth = 0, Width = 24, IsEnabled = item.Enabled, IsChecked = selected.Contains(item.Path) };
                    Chrome.Name(check, item.Path);
                    check.Click += (_, _) =>
                    {
                        if (check.IsChecked == true) selected.Add(item.Path);
                        else selected.Remove(item.Path);
                        Update();
                    };
                    boxes.Add(item.Path, check);
                    Place(row, check);
                    var details = H.Grid(H.Auto, H.Star(), H.Auto);
                    details.ColumnSpacing = 7;
                    var icon = Icon(outputs ? "\uE7B8" : "\uE943", 15, outputs ? Muted : Green);
                    Place(details, icon);
                    var fileName = Label(Path.GetFileName(item.Path), 13, Ink, true);
                    var parent = Path.GetDirectoryName(item.Path);
                    if (!string.IsNullOrEmpty(parent))
                        fileName.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
                        {
                            Text = "  " + parent,
                            Foreground = Brush(Muted),
                            FontSize = 11,
                            FontWeight = Microsoft.UI.Text.FontWeights.Normal
                        });
                    Place(details, fileName, column: 1);
                    Place(details, Label(Status(item), 12, item.Enabled && !outputs ? Green : Muted), column: 2);
                    var view = Flat(L.Format($"预览 {item.Path}"), details, () => Inspect(item));
                    ToolTipService.SetToolTip(view, item.Path);
                    Place(row, view, column: 1);
                    list.Children.Add(row);
                }
                offset += 80;
                if (offset >= items.Length) return;
                var more = new Button { Content = L.Text("加载更多") };
                more.Click += (_, _) => { list.Children.Remove(more); Page(); };
                list.Children.Add(more);
            }
            Page();
        }

        var projectFiles = files.Where(f => f.Kind != SimpleFileKind.Output).ToArray();
        foreach (var group in files.GroupBy(f => GitRepository.FileGroup(f.Path, f.Kind)).OrderBy(g => g.Key))
            Group(group.ToArray(), group.Key);
        if (files.Length == 0) groups.Children.Add(Hint(L.Text("工作区已是最新，没有待保存的改动。")));
        Update();
        var first = files.FirstOrDefault(f => f.File.Conflict && f.Path == previewPath) ?? files.FirstOrDefault(f => f.File.Conflict)
            ?? files.FirstOrDefault(f => f.Path == previewPath) ?? projectFiles.FirstOrDefault(f => selected.Contains(f.Path))
            ?? projectFiles.FirstOrDefault() ?? files.FirstOrDefault();
        if (first != null) await Inspect(first);
        else previewHost.Child = Hint(L.Text("选择文件后可在此查看改动。"));
    }
}
