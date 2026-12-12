using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Chrome;
using H = FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

internal sealed partial class SimpleModeView
{
    private string? selectedVersion;
    private const int PageSize = 60;

    private async Task ShowVersionsAsync(RepositorySnapshot snapshot, int id, string? revision)
    {
        var layout = Columns();
        var left = new Grid();
        H.Rows(left, H.Auto, H.Star(), H.Auto);
        var header = Bar();
        Place(header, Label(L.Text("版本记录"), 14, Ink, true));
        var recover = ActionButton(L.Text("找回版本"), "\uE7A7", () =>
            selectedVersion is string hash ? RecoverAsync(hash) : Task.CompletedTask, true);
        recover.IsEnabled = false;
        Place(header, recover, column: 2);
        Place(left, header);
        var list = new StackPanel { Spacing = 4, Padding = new(5, 5, 14, 5) };
        Place(left, new ScrollViewer { Content = list }, 1);
        var footer = Bar();
        footer.BorderThickness = new(0, 1, 0, 0);
        Place(footer, Icon(BranchGlyph, 14));
        Place(footer, Label(snapshot.Branch, 13), column: 1);
        Place(footer, ActionButton(L.Text("返回改动"), "", () => NavigateAsync("changes"), true), column: 2);
        Place(left, footer, 2);
        Place(layout, H.Card(left));

        var right = new Grid { RowSpacing = 8 };
        H.Rows(right, H.Auto, H.Star(), H.Star(1.5), H.Auto);
        if (receipt != null)
        {
            var saved = Bar();
            Place(saved, Icon("\uE73E", 16, Green));
            Place(saved, Label(receipt, 14, Ink, true), column: 1);
            Place(right, H.Card(saved));
        }
        var info = new Border();
        var diff = new Border();
        Place(right, H.Card(info), 1);
        Place(right, H.Card(diff), 2);
        Place(layout, right, column: 1);
        body.Child = layout;
        if (!snapshot.HasHead)
        {
            list.Children.Add(Hint(L.Text("保存第一个版本后，可在这里查看记录。")));
            return;
        }
        var head = snapshot.Branches.FirstOrDefault(b => b.Current)?.Hash ?? "HEAD";
        var versions = await repo.HistoryAsync(head, take: PageSize);
        if (id != generation) return;
        var first = versions.FirstOrDefault(c => c.Hash == selectedVersion);
        if (first == null && revision != null)
            first = (await repo.HistoryAsync(revision, take: 1)).FirstOrDefault();
        if (id != generation) return;
        first ??= versions.FirstOrDefault();
        var pending = await repo.LocalVersionsAsync(snapshot, remote);
        if (id != generation) return;
        if (remote is string target)
        {
            var bar = Bar();
            bar.BorderThickness = new(0);
            bar.Padding = new(12, 8, 12, 8);
            Place(bar, Icon("\uE753", 16, Green));
            var destination = target + " / " + GitRepository.UploadBranch(snapshot, target);
            var details = Label(pending?.Count > 0 ? L.Format($"{pending.Count} 个版本待上传") + "  ·  " + destination : destination, 13, Ink, true);
            ToolTipService.SetToolTip(details, destination);
            Place(bar, details, column: 1);
            var upload = new Button
            {
                Content = L.Text("上传版本"),
                IsEnabled = !Blocked(snapshot),
                MinWidth = 116,
                Style = (Style)Application.Current.Resources["AccentButtonStyle"]
            };
            upload.Click += async (_, _) => await mutate(L.Text("上传版本"), () => UploadAsync(snapshot, target));
            Place(bar, upload, column: 2);
            Place(right, H.Card(bar), 3);
        }

        Border? active = null;
        async Task Choose(GitCommit version, Border row)
        {
            if (id != generation) return;
            if (active != null) active.Background = null;
            active = row;
            row.Background = Brush(Tint);
            selectedVersion = version.Hash;
            recover.IsEnabled = true;
            preview?.Cancel();
            info.Child = diff.Child = null;
            var changed = await repo.CommitFilesAsync(version.Hash);
            if (id != generation || active != row) return;
            var details = new Grid();
            H.Rows(details, H.Auto, H.Star());
            var caption = new StackPanel { Padding = new(12, 9, 12, 8), Spacing = 3 };
            var subject = Label(version.Subject, 14, Ink, true);
            ToolTipService.SetToolTip(subject, (version.Subject + "\n" + version.Body).TrimEnd());
            caption.Children.Add(subject);
            caption.Children.Add(Label(version.Author + "  ·  " + version.CommitterDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                + "  ·  " + FileCount(changed.Count), 12, Muted));
            Place(details, caption);
            var files = H.List(H.FileTemplate());
            files.ItemsSource = changed.Select(f => new HistoryFileRow(f.Path, f.Status, f.OriginalPath)).ToArray();
            files.SelectionChanged += async (_, _) =>
            {
                if (files.SelectedItem is HistoryFileRow file && active == row && id == generation)
                    await PreviewAsync(diff, file.Path, token => repo.CommitDiffAsync(version.Hash, file.Path, token));
            };
            Place(details, files, 1);
            info.Child = details;
            if (changed.Count > 0) files.SelectedIndex = 0;
            else diff.Child = Hint(L.Text("没有可预览的文本差异。"));
        }

        int offset = 0;
        Border? initialRow = null;
        void Add(GitCommit version, bool outsidePage = false)
        {
            var row = new Border { CornerRadius = new(5) };
            if (version == first) initialRow = row;
            var lines = new StackPanel { Spacing = 4, Padding = new(6, 4, 6, 4) };
            var title = H.Grid(H.Star(), H.Auto);
            title.ColumnSpacing = 6;
            Place(title, Label(version.Subject, 13, Ink, true));
            ToolTipService.SetToolTip(title, version.Subject);
            if (pending != null && !outsidePage)
            {
                bool local = pending.Contains(version.Hash);
                var badge = Label(local ? L.Text("待上传") : L.Text("已在远程"), 11, local ? Green : Muted);
                ToolTipService.SetToolTip(badge, L.Text("上传状态按上次获取的远程记录显示，上传前会重新检查。"));
                Place(title, badge, column: 1);
            }
            lines.Children.Add(title);
            var metadata = Label(version.CommitterDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "  ·  " + version.ShortHash, 12, Muted);
            ToolTipService.SetToolTip(metadata, L.Text("上传状态按上次获取的远程记录显示，上传前会重新检查。"));
            lines.Children.Add(metadata);
            row.Child = Flat(version.Subject, lines, () => window.RunAsync(L.Text("版本记录"), () => Choose(version, row)));
            list.Children.Add(row);
        }
        void AddPage(IReadOnlyList<GitCommit> page)
        {
            foreach (var version in page)
                if (version.Hash != revision || initialRow == null) Add(version);
            offset += page.Count;
            if (page.Count < PageSize) return;
            var more = new Button { Content = L.Text("加载更多") };
            more.Click += async (_, _) => await window.RunAsync(L.Text("加载更多"), async () =>
            {
                more.IsEnabled = false;
                try
                {
                    var batch = await repo.HistoryAsync(head, skip: offset, take: PageSize);
                    if (id != generation) return;
                    list.Children.Remove(more);
                    AddPage(batch);
                }
                finally { more.IsEnabled = true; }
            });
            list.Children.Add(more);
        }
        if (first != null && !versions.Contains(first)) Add(first, true);
        AddPage(versions);
        if (first != null && initialRow != null) await Choose(first, initialRow);
    }
}
