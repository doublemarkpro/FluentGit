using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class ImportWizard
{
    private void ShowTemplates(StackPanel info)
    {
        var scan = project!;
        var catalog = new ImportTemplateCatalog(ClientSettings.Folder);
        var editor = new StackPanel { Spacing = 8 };
        var header = Wrapped(L.Text("工程模板中心") + "  ·  " + (activeTemplate?.Name ?? L.Text("按工程自动识别")), 14, Ink, true);
        info.Children.Add(new Expander { Header = header, Content = editor, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var fields = H.Grid(H.Star(), H.Star());
        fields.ColumnSpacing = 8;
        var choose = new ComboBox { Header = L.Text("从模板开始"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var title = new TextBox { Header = L.Text("模板名称"), MaxLength = 60 };
        Place(fields, choose);
        Place(fields, title, column: 1);
        editor.Children.Add(fields);
        var include = new TextBox { Header = L.Text("额外勾选"), MaxLength = 1024 };
        var exclude = new TextBox { Header = L.Text("建议忽略"), MaxLength = 1024 };
        editor.Children.Add(include);
        editor.Children.Add(exclude);
        editor.Children.Add(Wrapped(L.Text("例如 *.ld; *.cfg; Cache/。忽略优先，已勾选的文件除外。不会自动勾选凭据、编译产物和固件。")));
        var options = H.Grid(H.Star(), H.Star());
        options.ColumnSpacing = 8;
        string[] codecs = ["auto", "", "GB2312", "GBK", "UTF-8"];
        var encoding = new ComboBox { Header = L.Text("源码编码"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { L.Text("按工程自动识别"), L.Text("保留原编码"), "GB2312", "GBK", "UTF-8" } };
        var scope = new ComboBox { Header = L.Text("忽略范围"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { L.Text("随工程共享"), L.Text("仅此电脑") } };
        Place(options, encoding);
        Place(options, scope, column: 1);
        editor.Children.Add(options);
        editor.Children.Add(Wrapped(L.Text("应用会重新勾选文件。修改内置模板后请换名保存，自定义模板仅保存在本机。")));
        var actions = Row(6);
        var apply = new Button { Content = L.Text("仅本次应用") };
        var save = new Button { Content = L.Text("保存并应用") };
        var remove = new Button { Content = L.Text("删除模板") };
        var reset = new Button { Content = L.Text("恢复自动识别") };
        var confirm = new MenuFlyout();
        var delete = new MenuFlyoutItem { Text = L.Text("确认删除此模板") };
        confirm.Items.Add(delete);
        remove.Flyout = confirm;
        actions.Children.Add(apply);
        actions.Children.Add(save);
        actions.Children.Add(reset);
        actions.Children.Add(remove);
        editor.Children.Add(new ScrollViewer { HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = actions, Padding = new(0, 0, 0, 12) });
        var status = Wrapped("");
        editor.Children.Add(status);

        ImportTemplate[] templates = [];
        IReadOnlyList<ImportTemplate> saved = [];
        ImportTemplate? current = null;
        void Load(ImportTemplate? preselect)
        {
            var originals = ImportTemplateCatalog.Defaults.OrderByDescending(t => scan.Project.Types.Contains(t.Name));
            saved = catalog.Read();
            templates = originals.Concat(saved).ToArray();
            if (preselect != null && !templates.Contains(preselect)) templates = [.. templates, preselect];
            choose.ItemsSource = templates.Select(t => t.Name).ToArray();
            choose.SelectedIndex = preselect == null ? 0 : Array.IndexOf(templates, preselect);
        }
        choose.SelectionChanged += (_, _) =>
        {
            if (choose.SelectedIndex < 0) return;
            current = templates[choose.SelectedIndex];
            title.Text = current.Name;
            include.Text = current.Include;
            exclude.Text = current.Exclude;
            encoding.SelectedIndex = Array.IndexOf(codecs, current.Encoding);
            scope.SelectedIndex = current.ShareIgnore ? 0 : 1;
            remove.IsEnabled = saved.Contains(current);
            status.Text = "";
        };
        void Apply(ImportTemplate? template)
        {
            var suggestion = template?.Suggest(scan);
            selected.Clear();
            if (suggestion == null) selected.UnionWith(scan.Files.Where(f => f.Suggested).Select(f => f.Path));
            else selected.UnionWith(suggestion.Selected);
            activeTemplate = template;
            codec = suggestion?.Encoding ?? scan.SuggestedEncoding;
            shareIgnore = suggestion?.ShareIgnore ?? true;
            allSources = suggestion?.AllSources ?? (codec == ProjectImport.Keep);
            header.Text = L.Text("工程模板中心") + "  ·  " + (template?.Name ?? L.Text("按工程自动识别"));
            status.Text = L.Format($"已选 {selected.Count} 项") + "  ·  " + L.Text("下一步可以逐项调整。");
            DrawSteps();
            UpdateButtons();
        }
        ImportTemplate ReadForm() => new(title.Text.Trim(), include.Text.Trim(), exclude.Text.Trim(),
            codecs[encoding.SelectedIndex], scope.SelectedIndex == 0);
        void Attempt(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { status.Text = ex.Message; }
        }
        apply.Click += (_, _) => Attempt(() => Apply(ReadForm()));
        reset.Click += (_, _) => Apply(null);
        save.Click += (_, _) => Attempt(() =>
        {
            var template = ReadForm();
            catalog.Save(template, current?.Name == template.Name && saved.Contains(current) ? current : null);
            Load(template);
            Apply(template);
        });
        delete.Click += (_, _) => Attempt(() =>
        {
            if (current == null) return;
            catalog.Delete(current);
            if (activeTemplate == current) Apply(null);
            Load(null);
        });
        Attempt(() => Load(activeTemplate));
        if (current == null) apply.IsEnabled = save.IsEnabled = remove.IsEnabled = false;
    }
}
