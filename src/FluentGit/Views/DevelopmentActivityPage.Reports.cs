using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using static FluentGit.Chrome;

namespace FluentGit;

public sealed class ReportPreviewRow
{
    internal ActivityCommit? Commit { get; }
    public string Title { get; }
    public string Description { get; }
    public string Lines => Commit is { } c ? $"+{c.AddedLines}  −{c.DeletedLines}" : "";
    public string Hash => Commit?.Hash ?? "";
    public string ShortHash => Commit?.Hash[..8] ?? "";
    public Visibility GroupVisibility => Commit is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CommitVisibility => Commit is null ? Visibility.Collapsed : Visibility.Visible;
    internal ReportPreviewRow(ReportSection section) => (Title, Description) = (section.Name, section.Summary);
    internal ReportPreviewRow(ActivityReport report, ActivityCommit commit)
    {
        Commit = commit;
        Title = commit.Subject.Length > 0 ? commit.Subject : L.Text("（无提交主题）");
        Description = $"{commit.Time:yyyy-MM-dd HH:mm}  ·  {report.Project(commit)}  ·  {commit.Author}  ·  {commit.AuthorEmail}";
    }
}

internal sealed partial class DevelopmentActivityPage
{
    private void ReportClicked(object sender, RoutedEventArgs args)
    {
        var menu = new MenuFlyout();
        void Add(ReportPeriod period, string? caption = null)
        {
            string label = $"{caption ?? period.Title}    {period.Start:yyyy-MM-dd} – {period.End:yyyy-MM-dd}";
            menu.Items.Add(Item(label, () => window.RunAsync(L.Text("工作报告"), () => PreviewReportAsync(period))));
        }
        if (Start is { } start && End is { } end && start <= end)
        {
            Add(new(L.Text("工作报告"), start, end), L.Text("当前日期范围"));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        var presets = ReportPeriod.Presets(DateOnly.FromDateTime(DateTime.Today));
        foreach (var p in presets.Take(2)) Add(p with { Title = L.Text("周报") + " · " + p.Title });
        foreach (var p in presets.Skip(2)) Add(p with { Title = L.Text("月报") + " · " + p.Title });
        menu.ShowAt(ReportButton);
    }

    private async Task PreviewReportAsync(ReportPeriod period)
    {
        // Pin the page to the report range and apply the same filter once. This
        // also gives a timeline user the heatmap's line counts on demand.
        if (Start != period.Start || End != period.End || !haveLineCounts)
            await SetRangeAsync(period.Start, period.End, countLines: true);
        if (Visibility != Visibility.Visible || XamlRoot == null || activity == null || !haveLineCounts ||
            Start != period.Start || End != period.End || reading != null) return;
        if (activity.Errors.Count > 0)
            throw new InvalidOperationException(L.Text("部分仓库读取失败。请重新关联或取消勾选这些仓库，再生成完整报告。"));
        var selected = window.Settings.ActivityGroups().SelectMany(g => g).Where(p => p.Value.Selected)
            .Select(p => KeyValuePair.Create(p.Key, ProjectName(p.Key)));
        var report = new ActivityReport(period, commits, selected, authors, window.Settings.DeduplicateActivity, duplicates);
        var body = new StackPanel { Spacing = 8, Width = Math.Clamp(XamlRoot.Size.Width - 120, 240, 740) };
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(StarCol());
        header.ColumnDefinitions.Add(AutoCol());
        var totals = Label(report.Total.Summary, 15, Ink, true);
        totals.TextWrapping = TextWrapping.Wrap;
        Place(header, totals);
        var group = new ComboBox { ItemsSource = new[] { L.Text("按仓库"), L.Text("按作者") }, SelectedIndex = 0 };
        Chrome.Name(group, L.Text("报告分组"));
        Place(header, group, column: 1);
        body.Children.Add(header);
        var scope = Label(report.Scope, 12, Muted);
        ToolTipService.SetToolTip(scope, report.Scope);
        body.Children.Add(scope);
        var rows = new ListView
        {
            ItemTemplate = (DataTemplate)Resources["ReportEntry"],
            ItemContainerStyle = CommitList.ItemContainerStyle,
            IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
            MaxHeight = Math.Clamp(XamlRoot.Size.Height - 360, 120, 440)
        };
        Chrome.Name(rows, L.Text("报告明细"));
        var hint = Label(L.Text("点击提交查看差异。导出包含作者邮箱及完整提交哈希。"), 12, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        bool any = report.Total.Commits.Count > 0;
        if (any) body.Children.Add(rows);
        else hint.Text = L.Text("所选日期内没有提交。");
        body.Children.Add(hint);
        group.IsEnabled = any;
        void Populate()
        {
            var entries = new List<ReportPreviewRow>();
            foreach (var section in report.Sections(group.SelectedIndex == 1))
            {
                entries.Add(new(section));
                foreach (var commit in section.Commits) entries.Add(new(report, commit));
            }
            rows.ItemsSource = entries;
            if (entries.Count > 0) rows.ScrollIntoView(entries[0], ScrollIntoViewAlignment.Leading);
        }
        group.SelectionChanged += (_, _) => Populate();
        if (any) Populate();
        var dialog = new ContentDialog
        {
            Title = period.Title + "  ·  " + report.Dates, Content = body,
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, CloseButtonText = L.Text("关闭"),
            PrimaryButtonText = any ? L.Text("导出 Markdown") : "",
            SecondaryButtonText = any ? L.Text("导出 CSV") : ""
        };
        dialog.Resources["ContentDialogMaxWidth"] = 810d;
        ActivityCommit? target = null;
        rows.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not ReportPreviewRow { Commit: { } clicked }) return;
            target = clicked;
            dialog.Hide();
        };
        var result = await dialog.ShowAsync();
        if (target != null) await window.OpenActivityCommitAsync(target);
        else if (result != ContentDialogResult.None)
            await SaveReportAsync(report, group.SelectedIndex == 1, result == ContentDialogResult.Secondary);
    }

    private async Task SaveReportAsync(ActivityReport report, bool byAuthor, bool csv)
    {
        string extension = csv ? ".csv" : ".md";
        var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedFileName = FormattableString.Invariant($"FluentGit-{report.Period.Start:yyyyMMdd}-{report.Period.End:yyyyMMdd}") + extension,
            DefaultFileExtension = extension,
            SettingsIdentifier = "activity-report"
        };
        picker.FileTypeChoices.Add(csv ? "CSV" : "Markdown", [extension]);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        await report.SaveAsync(file.Path, byAuthor, csv);
        SetNotice(L.Format($"报告已保存到 {file.Path}"));
    }
}
