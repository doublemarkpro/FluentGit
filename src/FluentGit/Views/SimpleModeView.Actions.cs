using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private static StackPanel DialogBody(string introduction)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 320 };
        panel.Children.Add(new TextBlock { Text = introduction, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        return panel;
    }

    private static ListView SummaryList(IEnumerable<string> lines) => new()
    {
        ItemsSource = lines.ToArray(),
        SelectionMode = ListViewSelectionMode.None,
        MaxHeight = 230
    };

    private Task SaveAsync(RepositorySnapshot snapshot, SimpleProject project, Choice[] selection, string note, string? target)
        => mutate(L.Text("保存版本"), async () =>
        {
            string[] paths = selection.Select(f => f.Path).ToArray();
            var warnings = await repo.SimpleWarningsAsync(paths, project);
            if (warnings.Count > 0)
            {
                var review = DialogBody(L.Text("以下文件可能包含凭据、固件或编译产物。保存后它们将进入版本记录，请核对后再继续。"));
                review.Children.Add(SummaryList(warnings));
                if (!await window.DialogAsync(L.Text("请检查所选文件"), review, L.Text("仍然保存"))) return;
            }
            var identity = await repo.IdentityAsync();
            if (string.IsNullOrWhiteSpace(identity.Name) || string.IsNullOrWhiteSpace(identity.Email))
            {
                var fields = DialogBody(L.Text("版本记录会显示以下姓名和邮箱。设置只保存到当前仓库。"));
                var name = new TextBox { Header = L.Text("姓名"), Text = identity.Name };
                var email = new TextBox { Header = L.Text("邮箱"), Text = identity.Email };
                fields.Children.Add(name);
                fields.Children.Add(email);
                if (!await window.DialogAsync(L.Text("设置提交者身份"), fields, L.Text("继续保存"))) return;
                await repo.SetIdentityAsync(name.Text.Trim(), email.Text.Trim());
            }
            // A second edit can leave the Git status code unchanged while a dialog is open.
            if (selection.Any(f => f.LastWrite != File.GetLastWriteTimeUtc(Path.Combine(repo.Root, f.Path))))
                throw new InvalidOperationException(L.Text("所选文件已变化或包含部分暂存的改动，请刷新或切换到专业模式。"));
            await repo.SaveVersionAsync(snapshot, paths, note);
            FlushDraft(clear: true);
            tab = "history";
            selectedVersion = customNote = previewPath = null;
            receipt = L.Text("已保存到本机");
            selected.Clear();
            uploadOnSave = false;
            if (target != null)
                await window.RunAsync(L.Text("上传版本"), async () => await UploadAsync(await repo.SnapshotAsync(), target));
        });

    private async Task UploadAsync(RepositorySnapshot snapshot, string target)
    {
        SimpleUpload? review = null;
        await window.NetworkAsync(L.Text("检查远程"), async token =>
        {
            review = await repo.ReviewUploadAsync(snapshot, target, token);
        });
        if (review == null) return;
        if (review.Commits.Count == 0)
        {
            receipt = L.Text("远程已是最新版本");
            tab = "history";
            return;
        }
        await ConfirmUploadAsync(review);
    }

    private async Task ConfirmUploadAsync(SimpleUpload review)
    {
        var panel = DialogBody(review.DisplayAddress + "\n" + review.Branch + "  →  " + review.Remote + "/" + review.Destination);
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = L.Format($"将上传以下 {review.Commits.Count} 个版本，包含此前尚未上传的记录。")
        });
        if (review.CreatesBranch)
            panel.Children.Add(Hint(L.Text("远程没有该分支，上传会在远程创建它。")));
        panel.Children.Add(SummaryList(review.Commits.Select(v => v.Hash[..9] + "   " + v.Subject)));
        if (!await window.DialogAsync(L.Text("确认上传"), panel, L.Text("上传版本"))) return;
        await window.NetworkAsync(L.Text("上传版本"), token => repo.UploadVersionsAsync(review, token));
        receipt = L.Format($"已上传到 {review.Remote}/{review.Destination}");
        tab = "history";
    }

    private Task IgnoreAsync(string[] paths) => ChooseIgnoreAsync(window, repo, paths, mutate);

    internal static Task ChooseIgnoreAsync(MainWindow window, GitRepository repo, string[] paths,
        Func<string, Func<Task>, Task> mutate) => mutate(L.Text("忽略文件"), async () =>
    {
        var panel = DialogBody(L.Text("文件会保留在磁盘上。规则只对本机的这个仓库生效，可在「忽略规则」中撤销。"));
        var list = new ListView
        {
            ItemsSource = paths,
            SelectionMode = ListViewSelectionMode.Multiple,
            IsMultiSelectCheckBoxEnabled = true,
            MaxHeight = 185
        };
        list.SelectAll();
        var sameType = new CheckBox { Content = L.Text("以后也忽略同目录下的同类文件") };
        var patterns = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush(Muted), IsTextSelectionEnabled = true };
        panel.Children.Add(list);
        panel.Children.Add(sameType);
        panel.Children.Add(new ScrollViewer { MaxHeight = 88, Content = patterns, Padding = new(0, 0, 14, 0) });
        string[] Chosen() => list.SelectedItems.Cast<string>().ToArray();
        void ShowPatterns()
        {
            var rules = Chosen().Select(p => GitRepository.SimpleIgnorePattern(p, sameType.IsChecked == true)).Distinct();
            patterns.Text = string.Join("\n", rules);
        }
        ShowPatterns();
        list.SelectionChanged += (_, _) => ShowPatterns();
        sameType.Click += (_, _) => ShowPatterns();
        if (await window.DialogAsync(L.Text("忽略文件"), panel, L.Text("忽略")) && list.SelectedItems.Count > 0)
            await repo.IgnoreLocalAsync(Chosen(), sameType.IsChecked == true);
    });

    private void ShowRules()
    {
        var rules = repo.LocalIgnoreRules();
        var card = new Grid();
        H.Rows(card, H.Auto, H.Auto, H.Star());
        var caption = Bar();
        Place(caption, Icon("\uED1A", 15, Green));
        Place(caption, Label(L.Text("本机忽略规则") + "  " + rules.Count, 14, Ink, true), column: 1);
        var commands = Row(4);
        commands.Children.Add(ActionButton(L.Text("智能建议"), "\uE946", IgnoreSuggestionsAsync, true));
        commands.Children.Add(ActionButton(L.Text("返回改动"), "\uE72B", () => NavigateAsync("changes"), true));
        Place(caption, commands, column: 2);
        Place(card, caption);
        Place(card, Hint(L.Text("这里只显示简易模式添加的规则。取消忽略不会删除文件，也不会改动团队的 .gitignore。")), 1);
        var rows = new StackPanel { Padding = new(8, 0, 18, 8) };
        if (rules.Count == 0)
            rows.Children.Add(Hint(L.Text("在「本次改动」预览新文件时点击「忽略」，或为编译产物选择「批量忽略」。")));
        foreach (var rule in rules)
        {
            var row = H.Grid(H.Star(), H.Auto);
            row.BorderBrush = Brush(Line);
            row.BorderThickness = new(0, 0, 0, 1);
            row.Padding = new(6, 4, 6, 4);
            var path = Label(rule, 13);
            ToolTipService.SetToolTip(path, rule);
            Place(row, path);
            Place(row, ActionButton(L.Text("取消忽略"), "\uE7B3", () => mutate(L.Text("取消忽略"),
                () => repo.RestoreLocalRuleAsync(rule)), true), column: 1);
            rows.Children.Add(row);
        }
        Place(card, new ScrollViewer { Content = rows }, 2);
        body.Child = H.Card(card);
    }
}
