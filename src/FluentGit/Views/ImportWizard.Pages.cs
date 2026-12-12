using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class ImportWizard
{
    private void ShowDirectory()
    {
        body.Children.Add(Wrapped(L.Text("选择包含工程文件的目录。确认保存前不会修改工程文件。")));
        var picker = H.Grid(H.Star(), H.Auto);
        picker.ColumnSpacing = 6;
        var path = new TextBox { Text = folder, PlaceholderText = @"D:\DSP\MotorCtrl_F28335", MinWidth = 0 };
        Chrome.Name(path, L.Text("工程目录"));
        Place(picker, path);
        var browse = new Button { Content = ActionContent(L.Text("选择目录"), "\uE8E5") };
        Chrome.Name(browse, L.Text("选择目录"));
        browse.Click += async (_, _) => await RunAsync(async () =>
        {
            if (await window.PickFolderAsync() is not string directory || closed) return;
            path.Text = directory;
            await ScanAsync();
        });
        Place(picker, browse, column: 1);
        body.Children.Add(picker);
        var info = new StackPanel { Spacing = 12 };
        body.Children.Add(info);
        path.TextChanging += (_, _) =>
        {
            if (folder == path.Text) return;
            folder = path.Text;
            project = null;
            existing = null;
            info.Children.Clear();
            ShowWarning("");
            DrawSteps();
            UpdateButtons();
        };
        if (existing != null)
        {
            info.Children.Add(Summary(Detail(BranchGlyph, L.Text("已有 Git 仓库"), existing.Root)));
            info.Children.Add(Tip(L.Text("将直接打开原仓库，保留所有版本、分支和模式设置。")));
        }
        else if (project != null)
        {
            int legacy = project.Files.Count(f => f.Encoding == SourceEncoding.Legacy);
            int unknown = project.Files.Count(f => f.Encoding == SourceEncoding.Unknown);
            int outputs = project.Files.Count(f => f.Kind is SimpleFileKind.Output or SimpleFileKind.Firmware);
            int privateCount = project.Files.Count(f => f.Kind == SimpleFileKind.Sensitive);
            var files = L.Format($"编译产物和固件 {outputs} 个 · 可能含凭据 {privateCount} 个");
            var codes = legacy > 0 ? L.Format($"{legacy} 个文件可能使用 GB2312 或 GBK。请核对中文预览。")
                : L.Text("默认保留原始字节，不自动转换。");
            if (unknown > 0) codes += " " + L.Format($"{unknown} 个文件无法确定编码。");
            info.Children.Add(Summary(
                Detail("\uE8F1", Path.GetFileName(project.Root), ProjectType),
                Detail("\uE8B7", L.Format($"{project.Files.Count} 个文件"), files, 1, L.Text("检查文件")),
                Detail("\uE943", L.Text("源码编码"), codes, 2, L.Text("查看编码"))));
            if (project.Skipped > 0) info.Children.Add(Wrapped(L.Format($"已跳过 {project.Skipped} 个嵌套仓库、链接或不可用项目。")));
            info.Children.Add(Tip(L.Text("已找到 Git。下一步可调整文件和忽略规则。")));
            ShowTemplates(info);
            var rescan = new Button { Content = ActionContent(L.Text("重新扫描"), "\uE72C") };
            rescan.Click += async (_, _) => await RunAsync(ScanAsync);
            info.Children.Add(rescan);
        }
        else info.Children.Add(Tip(L.Text("自动识别工程、编译产物和源码编码。已使用 Git 的目录会直接打开原仓库。")));
    }

    private void ShowFiles()
    {
        var files = project!.Files;
        body.Children.Add(Wrapped(L.Text("只保存勾选的文件。展开分组可逐个选择，取消勾选不会删除文件。")));
        if (activeTemplate != null) body.Children.Add(Tip(L.Format($"已套用「{activeTemplate.Name}」。模板忽略规则只匹配扫描到且未勾选的文件。")));
        var groups = new StackPanel();
        body.Children.Add(H.Card(groups));
        var title = H.Grid(H.Star(), H.Auto);
        Place(title, Label(L.Text("忽略规则"), 14, Ink, true));
        var scope = new ComboBox { ItemsSource = new[] { L.Text("随工程共享"), L.Text("仅此电脑") }, SelectedIndex = shareIgnore ? 0 : 1 };
        Chrome.Name(scope, L.Text("忽略范围"));
        Place(title, scope, column: 1);
        body.Children.Add(title);
        var rulesView = new StackPanel { Spacing = 6 };
        body.Children.Add(rulesView);
        body.Children.Add(Wrapped(L.Text("为未选的编译产物和固件追加规则。可能含凭据的文件仅在本机排除，已有规则文件将保留。")));
        void Update()
        {
            var rules = project.Rules(Options);
            rulesView.Children.Clear();
            if (shareIgnore) rulesView.Children.Add(Code(ImportRules.IgnoreName, rules.Shared));
            if (!shareIgnore || rules.Local.Length > 0) rulesView.Children.Add(Code(".git/info/exclude", rules.Local));
            DrawSteps();
            UpdateButtons();
        }
        scope.SelectionChanged += (_, _) => { shareIgnore = scope.SelectedIndex == 0; Update(); };

        string Group(ImportFile f)
        {
            if (f.IsRule) return L.Text("已有规则文件");
            return f.Kind switch
            {
                SimpleFileKind.Output => L.Text("编译产物"),
                SimpleFileKind.Firmware => L.Text("固件"),
                SimpleFileKind.Sensitive => L.Text("可能含有凭据"),
                SimpleFileKind.Other => L.Text("其他文件"),
                _ when f.Path.Split('/').SkipLast(1).Any(p => p.ToLowerInvariant() is "test" or "tests") => L.Text("单元测试"),
                _ when f.Encoding != SourceEncoding.NotSource && Path.GetExtension(f.Path).ToLowerInvariant() != ".cmd" => L.Text("源码与头文件"),
                _ => L.Text("工程配置")
            };
        }

        foreach (var group in files.GroupBy(Group).OrderBy(g => g.First().Kind))
        {
            var entries = group.ToArray();
            bool locked = entries[0].IsRule || entries[0].Kind == SimpleFileKind.Sensitive;
            var row = H.Grid(H.Auto, H.Star(), H.Auto);
            row.Padding = new(10, 3, 6, 3);
            row.ColumnSpacing = 5;
            if (groups.Children.Count != 0) row.BorderThickness = new(0, 1, 0, 0);
            row.BorderBrush = Brush(Line);
            var check = new CheckBox { MinWidth = 0, Width = 25, IsEnabled = !locked };
            Chrome.Name(check, group.Key);
            Place(row, check);
            var titleButton = new Button { Content = Label(group.Key, 13, Ink, true), BorderThickness = new(0), Background = Brush(Paper),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new(3) };
            Chrome.Name(titleButton, L.Text("展开") + " " + group.Key);
            Place(row, titleButton, column: 1);
            var count = Label("", 12, Muted);
            var more = new Button { BorderThickness = new(0), Background = Brush(Paper), Padding = new(4, 2, 4, 2) };
            var end = Row(5);
            end.Children.Add(count);
            end.Children.Add(more);
            Place(row, end, column: 2);
            groups.Children.Add(row);
            var details = new StackPanel { Padding = new(22, 4, 10, 5), Background = Brush(CanvasColor), Visibility = Visibility.Collapsed };
            groups.Children.Add(details);

            void Mark()
            {
                int n = entries.Count(f => selected.Contains(f.Path));
                check.IsChecked = n == 0 ? false : n == entries.Length ? true : null;
                count.Text = $"{n} / {entries.Length}";
            }
            void Expand(bool open)
            {
                more.Content = Icon(open ? "\uE70E" : "\uE70D", 12);
                Chrome.Name(more, (open ? L.Text("折叠") : L.Text("展开")) + " " + group.Key);
                details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                if (open && details.Children.Count == 0) Page();
            }
            void Page()
            {
                int offset = details.Children.Count;
                foreach (var entry in entries.Skip(offset).Take(60))
                {
                    var item = new CheckBox { IsEnabled = !locked, IsChecked = selected.Contains(entry.Path),
                        Content = Wrapped(entry.Path, 13, Ink), HorizontalAlignment = HorizontalAlignment.Stretch };
                    Chrome.Name(item, entry.Path);
                    item.Click += (_, _) =>
                    {
                        if (item.IsChecked == true) selected.Add(entry.Path); else selected.Remove(entry.Path);
                        Mark();
                        Update();
                    };
                    details.Children.Add(item);
                }
                if (details.Children.Count >= entries.Length) return;
                var load = new Button { Content = L.Text("加载更多") };
                load.Click += (_, _) => { details.Children.Remove(load); Page(); };
                details.Children.Add(load);
            }
            titleButton.Click += (_, _) => Expand(details.Visibility != Visibility.Visible);
            more.Click += (_, _) => Expand(details.Visibility != Visibility.Visible);
            check.Click += (_, _) =>
            {
                bool on = entries.Any(f => !selected.Contains(f.Path));
                foreach (var entry in entries)
                    if (on) selected.Add(entry.Path); else selected.Remove(entry.Path);
                details.Children.Clear();
                if (details.Visibility == Visibility.Visible) Page();
                Mark();
                Update();
            };
            Mark();
            Expand(false);
        }
        Update();
    }

    private Border Code(string title, string[] lines)
    {
        var view = new StackPanel { Spacing = 5, Padding = new(12, 9, 12, 9) };
        view.Children.Add(Label(title, 13, Ink, true));
        var text = Wrapped(lines.Length == 0 ? L.Text("无需新增规则") : string.Join("\n", lines), window.Settings.TreeFontSize, Ink);
        text.IsTextSelectionEnabled = true;
        text.FontFamily = new FontFamily(window.Settings.TreeFontFamily);
        text.Margin = new(0, 0, 14, 0);
        view.Children.Add(new ScrollViewer { Content = text, MaxHeight = 104 });
        return H.Card(view);
    }

    private void ShowEncoding()
    {
        var files = project!.Files.Where(f => selected.Contains(f.Path) && f.Encoding is SourceEncoding.Ascii or SourceEncoding.Legacy or SourceEncoding.Utf8)
            .OrderByDescending(f => f.Encoding == SourceEncoding.Legacy).ThenByDescending(f => f.Encoding == SourceEncoding.Utf8).ToArray();
        body.Children.Add(Wrapped(L.Text("只检查已勾选的源码。选择文件当前使用的编码，核对中文预览。已有编码规则会保留。")));
        var fields = H.Grid(H.Star(1.4), H.Star());
        fields.ColumnSpacing = 10;
        var scope = new ComboBox { Header = L.Text("应用范围"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { L.Text("仅识别出的旧编码范围"), L.Text("已选源码和头文件") }, SelectedIndex = allSources ? 1 : 0 };
        Place(fields, scope);
        string[] encodings = [ProjectImport.Keep, "GB2312", "GBK", "UTF-8"];
        var select = new ComboBox { Header = L.Text("当前编码"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { L.Text("保留原编码"), "GB2312", "GBK", "UTF-8" }, SelectedIndex = Array.IndexOf(encodings, codec) };
        Place(fields, select, column: 1);
        body.Children.Add(fields);
        var source = new ComboBox { Header = L.Text("预览文件"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = files.Select(f => f.Path).ToArray(), SelectedIndex = files.Length > 0 ? 0 : -1 };
        if (files.Length != 0) body.Children.Add(source);
        var previews = new StackPanel { Spacing = 8 };
        body.Children.Add(previews);
        void Draw()
        {
            ShowWarning("");
            scope.IsEnabled = codec != ProjectImport.Keep;
            previews.Children.Clear();
            if (source.SelectedIndex >= 0)
            {
                var file = files[source.SelectedIndex];
                var encoding = file.ExistingEncoding ?? (allSources || file.Encoding == SourceEncoding.Legacy ? codec : ProjectImport.Keep);
                try { previews.Children.Add(Code(file.Path, [project.Preview(file, encoding)])); }
                catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    ShowWarning(L.Format($"无法按当前编码预览 {file.Path}，请检查文件或重新扫描。"));
                }
            }
            previews.Children.Add(Code(AttributeDocument.FileName, project.Rules(Options).Attributes));
            DrawSteps();
        }
        select.SelectionChanged += (_, _) => { if (select.SelectedIndex >= 0) { codec = encodings[select.SelectedIndex]; Draw(); } };
        scope.SelectionChanged += (_, _) => { allSources = scope.SelectedIndex == 1; Draw(); };
        source.SelectionChanged += (_, _) => Draw();
        Draw();
        body.Children.Add(Tip(L.Text("按规则保存时 Git 会将源码转为 UTF-8，检出时还原。保留原编码不会追加转换规则。")));
    }

    private void ShowReview()
    {
        var rules = project!.Rules(Options);
        int total = selected.Count + rules.AddedFiles(selected);
        body.Children.Add(Summary(
            Detail("\uE8B7", Path.GetFileName(project.Root), project.Root, 0, L.Text("更换")),
            Detail("\uE8F1", L.Text("工程模板"), activeTemplate?.Name ?? L.Text("按工程自动识别"), 0),
            Detail("\uE8A5", L.Format($"本次保存 {total} 个文件"), L.Format($"共享忽略规则 {rules.Shared.Length} 条 · 本机排除 {rules.Local.Length} 条"), 1),
            Detail("\uE943", rules.Attributes.Length == 0 ? L.Text("保留原编码") : codec,
                L.Format($"新增 {rules.Attributes.Length} 条文件属性规则"), 2)));
        var message = new TextBox { Header = L.Text("版本说明"), Text = note };
        message.TextChanging += (_, _) => { note = message.Text; UpdateButtons(); };
        body.Children.Add(message);
        var author = H.Grid(H.Star(), H.Star());
        author.ColumnSpacing = 10;
        var who = new TextBox { Header = L.Text("姓名"), Text = name };
        var address = new TextBox { Header = L.Text("邮箱"), Text = email };
        who.TextChanging += (_, _) => { name = who.Text; UpdateButtons(); };
        address.TextChanging += (_, _) => { email = address.Text; UpdateButtons(); };
        Place(author, who);
        Place(author, address, column: 1);
        body.Children.Add(author);
        body.Children.Add(Tip(L.Text("将在本机创建 main 分支，提交者信息仅设置到此仓库。保存后可在简易模式单独添加远程并上传。")));
    }
}
