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
            .Select(p => KeyValuePair.Create(p.Key, ProjectName(p.Key))).ToArray();
        var report = new ActivityReport(period, commits, selected, authors, window.Settings.DeduplicateActivity, duplicates)
        {
            Groups = window.Settings.ActivityRepositories.ToDictionary(p => p.Key, p => p.Value.Group, StringComparer.OrdinalIgnoreCase)
        };
        var projectNames = selected.ToDictionary(StringComparer.OrdinalIgnoreCase);
        var releases = (await new EngineeringCatalog(ClientSettings.Folder).EntriesAsync())
            .Where(r => projectNames.ContainsKey(r.Root) && DateOnly.FromDateTime(r.Manifest.CreatedUtc.LocalDateTime) is var day &&
                        day >= period.Start && day <= period.End)
            .Select(r => $"{r.Manifest.CreatedUtc.LocalDateTime:yyyy-MM-dd}  {projectNames[r.Root]} · {r.Manifest.Target} · {r.Manifest.Version} · {r.Manifest.Commit[..8]}")
            .ToArray();
        if (XamlRoot == null || Visibility != Visibility.Visible) return;
        var body = new StackPanel { Spacing = 8, Width = Math.Clamp(XamlRoot.Size.Width - 120, 240, 740) };
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(StarCol());
        header.ColumnDefinitions.Add(AutoCol());
        var totals = Label(report.Total.Summary, 15, Ink, true);
        totals.TextWrapping = TextWrapping.Wrap;
        Place(header, totals);
        var group = new ComboBox { ItemsSource = new[] { L.Text("按仓库"), L.Text("按作者"), L.Text("按项目组") }, SelectedIndex = 0 };
        Chrome.Name(group, L.Text("报告分组"));
        Place(header, group, column: 1);
        body.Children.Add(header);
        var scope = Label(report.Scope, 12, Muted);
        ToolTipService.SetToolTip(scope, report.Scope);
        body.Children.Add(scope);
        var actions = Row(8);
        var excel = new Button { Content = L.Text("导出 Excel") };
        var edit = new Button { Content = L.Text("报告模板") };
        var include = new CheckBox { Content = L.Format($"附上固件记录 ({releases.Length})"), Visibility = releases.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
        actions.Children.Add(excel); actions.Children.Add(edit); actions.Children.Add(include);
        body.Children.Add(actions);
        var template = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 3000,
            Text = window.Settings.ReportTemplate, Visibility = Visibility.Collapsed, Height = 84,
            Header = L.Text("导出时记住模板，可用变量") + "  {period}  {projects}  {commits}  {added}  {deleted}" };
        var cover = Label("", 12, Muted);
        cover.TextWrapping = TextWrapping.Wrap;
        var summary = new ScrollViewer { Content = cover, MaxHeight = 74 };
        body.Children.Add(template); body.Children.Add(summary);
        void PreviewCover()
        {
            report.Cover = report.RenderTemplate(template.Text.Trim());
            if (include.IsChecked == true)
                report.Cover = (report.Cover + "\n" + L.Text("固件发布记录") + "\n" + string.Join("\n", releases)).Trim();
            cover.Text = report.Cover;
            summary.Visibility = report.Cover.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        template.TextChanged += (_, _) => PreviewCover();
        include.Click += (_, _) => PreviewCover();
        edit.Click += (_, _) => template.Visibility = template.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        PreviewCover();
        var rows = new ListView
        {
            ItemTemplate = (DataTemplate)Resources["ReportEntry"],
            ItemContainerStyle = CommitList.ItemContainerStyle,
            IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
            MaxHeight = Math.Clamp(XamlRoot.Size.Height - 490, 110, 388)
        };
        Chrome.Name(rows, L.Text("报告明细"));
        var hint = Label(L.Text("点击提交查看差异。导出包含作者邮箱及完整提交哈希。") + "\n" +
            L.Text("CSV 仅导出提交明细，模板和固件记录会写入 Markdown 与 Excel。"), 12, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        bool any = report.Total.Commits.Count > 0;
        if (any) body.Children.Add(rows);
        else hint.Text = L.Text("所选日期内没有提交。");
        body.Children.Add(hint);
        group.IsEnabled = any;
        excel.IsEnabled = any || releases.Length > 0;
        void Populate()
        {
            report.GroupedProjects = group.SelectedIndex == 2;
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
        bool workbook = false;
        excel.Click += (_, _) => { workbook = true; dialog.Hide(); };
        ActivityCommit? target = null;
        rows.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not ReportPreviewRow { Commit: { } clicked }) return;
            target = clicked;
            dialog.Hide();
        };
        var result = await dialog.ShowAsync();
        if (target != null) await window.OpenActivityCommitAsync(target);
        else if (workbook || result != ContentDialogResult.None)
        {
            if (await SaveReportAsync(report, group.SelectedIndex == 1, result == ContentDialogResult.Secondary, workbook))
            {
                window.Settings.ReportTemplate = template.Text;
                window.Settings.Save();
            }
        }
    }

    private async Task<bool> SaveReportAsync(ActivityReport report, bool byAuthor, bool csv, bool workbook)
    {
        string extension = workbook ? ".xlsx" : csv ? ".csv" : ".md";
        var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedFileName = FormattableString.Invariant($"FluentGit-{report.Period.Start:yyyyMMdd}-{report.Period.End:yyyyMMdd}") + extension,
            DefaultFileExtension = extension,
            SettingsIdentifier = "activity-report"
        };
        picker.FileTypeChoices.Add(workbook ? "Excel" : csv ? "CSV" : "Markdown", [extension]);
        if (await picker.PickSaveFileAsync() is not { } file) return false;
        if (workbook) await ActivityWorkbook.SaveAsync(report, file.Path, byAuthor);
        else await report.SaveAsync(file.Path, byAuthor, csv);
        SetNotice(L.Format($"报告已保存到 {file.Path}"));
        return true;
    }
}
