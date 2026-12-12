using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private AttributeDocument? attributeSource;
    private string draft = "";
    private (string Before, string After)? lastPreset;
    private string patterns = "*.c, *.h";
    private string encoding = "GB2312";

    private void ShowAttributes(RepositorySnapshot snapshot)
    {
        var current = repo.ReadAttributes();
        if (attributeSource == null || draft == attributeSource.Text)
        {
            attributeSource = current;
            draft = current.Text;
            lastPreset = null;
        }
        var original = attributeSource;
        var layout = Columns();
        var panel = new StackPanel { Padding = new(14, 12, 18, 12), Spacing = 10 };
        panel.Children.Add(Label(L.Text("设置源码编码"), 15, Ink, true));
        var types = new TextBox { Header = L.Text("文件类型或目录"), Text = patterns, PlaceholderText = "*.c, *.h" };
        var codec = new ComboBox { Header = L.Text("工作区编码"), ItemsSource = new[] { "GB2312", "GBK", "UTF-8" },
            SelectedItem = encoding, HorizontalAlignment = HorizontalAlignment.Stretch };
        types.TextChanging += (_, _) => patterns = types.Text;
        codec.SelectionChanged += (_, _) => encoding = (string)codec.SelectedItem;
        panel.Children.Add(types);
        var choose = Row(6);
        choose.Children.Add(ActionButton(L.Text("选择目录"), "\uE8B7", () => BrowseAsync(true), true));
        choose.Children.Add(ActionButton(L.Text("选择文件"), "\uE8A5", () => BrowseAsync(false), true));
        panel.Children.Add(choose);
        Task BrowseAsync(bool folder) => window.RunAsync(L.Text("选择源码范围"), async () =>
        {
            var path = folder ? await window.PickFolderAsync() :
                (await new Microsoft.Windows.Storage.Pickers.FileOpenPicker(window.AppWindow.Id).PickSingleFileAsync())?.Path;
            if (path == null) return;
            var relative = Path.GetRelativePath(repo.Root, path).Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) ||
                relative.IndexOfAny([',', '，', ';', '；']) >= 0)
                throw new ArgumentException(L.Text("请选择当前仓库内的目录或文件，路径不能包含逗号或分号。"));
            var prefix = relative == "." ? "" : relative + "/";
            types.Text = folder ? $"{prefix}*.c, {prefix}*.h" : relative;
        });
        panel.Children.Add(codec);
        var insert = new Button { Content = L.Text("插入或更新规则"), HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(insert);
        var note = Hint(L.Text("请选择文件当前的编码。Git 保存时转为 UTF-8，检出时还原。可指定单个文件或按目录匹配，例如 Old src/*.c。"));
        note.Margin = new(0, 2, 2, 0);
        panel.Children.Add(note);
        Place(layout, H.Card(new ScrollViewer { Content = panel }));

        var right = new Grid();
        H.Rows(right, H.Auto, H.Star(), H.Auto, H.Auto);
        var header = Bar();
        Place(header, Icon("\uE943", 15, Green));
        Place(header, Label(AttributeDocument.FileName, 14, Ink, true), column: 1);
        Place(header, ActionButton(L.Text("重新加载"), "\uE72C", async () =>
        {
            if (draft != original.Text && !await window.DialogAsync(L.Text("重新加载"),
                L.Text("放弃未写入的属性修改并从磁盘重新加载？"), L.Text("重新加载"))) return;
            attributeSource = null;
            await NavigateAsync("attributes");
        }), column: 2);
        Place(right, header);

        var editor = new TextBox
        {
            AcceptsReturn = true, Text = draft, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily(window.Settings.TreeFontFamily), FontSize = window.Settings.TreeFontSize,
            VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            Margin = new(12, 12, 12, 0), Padding = new(8, 6, 18, 14),
            PlaceholderText = L.Text("可插入编码规则，也可在这里直接编辑 .gitattributes。")
        };
        Chrome.Name(editor, AttributeDocument.FileName);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        Place(right, editor, 1);
        bool stale = original != current;
        var hint = Hint(stale ? L.Text("属性文件或匹配范围已改变，请重新加载后检查。")
            : L.Text("写入后请在「本次改动」核对并保存 .gitattributes。规则随提交共享，其他成员也需要支持此编码的 Git。"));
        Place(right, hint, 2);
        var footer = Bar();
        footer.BorderThickness = new(0, 1, 0, 0);
        footer.Padding = new(8, 8, 12, 8);
        Place(footer, ActionButton(L.Text("返回改动"), "\uE72B", () => NavigateAsync("changes"), true));
        var write = new Button { Content = L.Text("检查并写入"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        Place(footer, write, column: 2);
        void Update()
        {
            draft = editor.Text.ReplaceLineEndings(original.NewLine);
            write.IsEnabled = !stale && !Blocked(snapshot) && draft != original.Text;
        }
        editor.TextChanging += (_, _) => Update();
        insert.Click += (_, _) =>
        {
            try
            {
                // A narrower retry replaces the previous draft preset. Manual edits always win.
                var before = lastPreset is { } preset && draft == preset.After ? preset.Before : draft;
                var updated = AttributeDocument.WithEncoding(before, patterns, encoding);
                editor.Text = updated;
                lastPreset = (before, updated.ReplaceLineEndings(original.NewLine));
                editor.SelectionStart = editor.Text.Length;
                editor.Focus(FocusState.Programmatic);
                hint.Text = L.Text("规则已插入草稿，请检查后写入。");
            }
            catch (ArgumentException error) { hint.Text = error.Message; }
        };
        write.Click += async (_, _) => await WriteAttributesAsync(original, draft);
        Update();
        Place(right, footer, 3);
        Place(layout, H.Card(right), column: 1);
        body.Child = layout;
    }

    private Task WriteAttributesAsync(AttributeDocument original, string text) => mutate(L.Text("写入文件属性"), async () =>
    {
        var review = await repo.ReviewAttributesAsync(original, text);
        var panel = DialogBody(L.Format($"将写入仓库根目录的 .gitattributes。编码规则变化涉及 {review.Affected.Count} 个文件，磁盘上的源码保持原样。"));
        if (review.Affected.Count != 0)
        {
            var clean = review.CleanTracked.ToHashSet(StringComparer.Ordinal);
            panel.Children.Add(SummaryList(review.Affected.Select(p => clean.Contains(p) ? L.Text("已跟踪") + "   " + p : p)));
        }
        var normalize = new CheckBox { Content = L.Format($"重新规范化 {review.CleanTracked.Count} 个未改动的已跟踪文件") };
        if (review.CleanTracked.Count > 0)
        {
            panel.Children.Add(normalize);
            panel.Children.Add(Hint(L.Text("若旧版本已保存过非 UTF-8 源码，建议勾选。Git 会暂存转换后的差异，请和属性文件一起保存版本。")));
        }
        if (!await window.DialogAsync(L.Text("确认文件属性"), panel, L.Text("写入规则"))) return;
        await repo.ApplyAttributesAsync(review, normalize.IsChecked == true);
        attributeSource = null;
        tab = "changes";
        selected.Add(AttributeDocument.FileName);
        previewPath = AttributeDocument.FileName;
        if (normalize.IsChecked == true) selected.UnionWith(review.CleanTracked);
    });
}
