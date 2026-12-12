using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static FluentGit.Chrome;

namespace FluentGit;

internal sealed partial class MainWindow
{
    private async Task SurveyEncodingsAsync()
    {
        var repo = current!.Repository;
        IReadOnlyList<SourceEncodingFinding> findings = [];
        await NetworkAsync(L.Text("编码检查"), async token =>
            findings = await repo.InspectSourceEncodingsAsync(token));
        if (current?.Repository != repo) return;

        static string Description(SourceCodec type) => type switch
        {
            SourceCodec.Ascii => "ASCII",
            SourceCodec.Utf8 => "UTF-8",
            SourceCodec.Utf8Bom => "UTF-8 BOM",
            SourceCodec.Gb2312Compatible => L.Text("GB2312 兼容 / GBK"),
            SourceCodec.Gbk => "GBK",
            SourceCodec.Skipped => L.Text("已跳过"),
            _ => L.Text("无法识别")
        };
        var summary = string.Join("   ·   ", findings.GroupBy(r => r.Codec).Select(g => $"{Description(g.Key)} {g.Count()}"));
        var panel = new StackPanel { Spacing = 9, MinWidth = 330 };
        panel.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = L.Text("基于字节推测，GB2312 与 GBK 可能无法区分。仅检查源码、头文件与配置，单文件上限 2 MiB，总计 512 MiB。"), TextWrapping = TextWrapping.Wrap });
        var choices = new ComboBox { ItemsSource = new[] { L.Text("全部文件"), L.Text("属性可能不符"), L.Text("可添加规则"), L.Text("需要人工确认") }, SelectedIndex = 0 };
        var list = new ListView { MaxHeight = 260 };
        var suggestion = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 110 };
        var copy = new Button { Content = L.Text("复制所选规则") };
        copy.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText(suggestion.Text);
            Clipboard.SetContent(data);
        };
        SourceEncodingFinding[] visible = [];
        void ShowRule()
        {
            var row = list.SelectedIndex >= 0 && list.SelectedIndex < visible.Length ? visible[list.SelectedIndex] : null;
            suggestion.Text = row?.Rule ?? (row?.Mismatch == true ? L.Text("检测与属性不一致，请用原编辑器核对编码后再修改 .gitattributes。")
                : L.Text("确认编码后，可将建议规则粘贴到「文件属性」。本次检查不会修改文件。"));
            copy.IsEnabled = row?.Rule != null;
        }
        void Filter()
        {
            visible = findings.Where(f => choices.SelectedIndex switch
            {
                1 => f.Mismatch,
                2 => f.Rule != null,
                3 => f.Codec is SourceCodec.Unknown or SourceCodec.Skipped,
                _ => true
            }).OrderByDescending(f => f.Mismatch).ThenByDescending(f => f.Rule != null).ToArray();
            list.ItemsSource = visible.Select(f => $"{(f.Mismatch ? "!   " : "")}{f.Path}\n{Description(f.Codec)}   ·   Git   {f.Declared ?? "—"}").ToArray();
            list.SelectedIndex = visible.Length > 0 ? 0 : -1;
            ShowRule();
        }
        list.SelectionChanged += (_, _) => ShowRule();
        choices.SelectionChanged += (_, _) => Filter();
        Filter();
        panel.Children.Add(choices);
        panel.Children.Add(list);
        panel.Children.Add(suggestion);
        panel.Children.Add(copy);
        await NoticeAsync(L.Text("工程编码检查"), panel);
    }
}
