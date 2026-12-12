using System.Globalization;
using System.Text;

namespace FluentGit.Core;

public sealed record ReportPeriod(string Title, DateOnly Start, DateOnly End)
{
    public static ReportPeriod[] Presets(DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var first = new DateOnly(today.Year, today.Month, 1);
        return [
            new(L.Text("本周"), monday, today), new(L.Text("上周"), monday.AddDays(-7), monday.AddDays(-1)),
            new(L.Text("本月"), first, today), new(L.Text("上月"), first.AddMonths(-1), first.AddDays(-1))
        ];
    }
}

public sealed record ReportSection(string Name, IReadOnlyList<ActivityCommit> Commits)
{
    public long Added { get; } = Commits.Sum(c => c.AddedLines);
    public long Deleted { get; } = Commits.Sum(c => c.DeletedLines);
    public string Summary => L.Format($"{Commits.Count} 条提交 · 新增 {Added} 行 · 删除 {Deleted} 行");
}

// A frozen, filtered result shared by the preview and export formats.
// Absolute repository paths are used for identity but never included in a report.
public sealed class ActivityReport
{
    private readonly Dictionary<string, string> projects = new(StringComparer.OrdinalIgnoreCase);
    public ReportPeriod Period { get; }
    public ReportSection Total { get; }
    public string Scope { get; }
    public string Cover { get; set; } = "";
    public bool GroupedProjects { get; set; }
    public IReadOnlyDictionary<string, string> Groups { get; init; } = new Dictionary<string, string>();
    public string RenderTemplate(string template) => template.Replace("{period}", Dates)
        .Replace("{commits}", Total.Commits.Count.ToString(CultureInfo.InvariantCulture))
        .Replace("{projects}", projects.Count.ToString(CultureInfo.InvariantCulture))
        .Replace("{added}", Total.Added.ToString(CultureInfo.InvariantCulture))
        .Replace("{deleted}", Total.Deleted.ToString(CultureInfo.InvariantCulture));
    public string Dates => FormattableString.Invariant($"{Period.Start:yyyy-MM-dd} – {Period.End:yyyy-MM-dd}");

    public ActivityReport(ReportPeriod period, IReadOnlyList<ActivityCommit> filteredCommits,
        IEnumerable<KeyValuePair<string, string>> selectedProjects, IEnumerable<string> authorEmails,
        bool deduplicate, int duplicates)
    {
        Period = period;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, alias) in selectedProjects)
        {
            var label = alias;
            for (int suffix = 2; !names.Add(label); suffix++) label = $"{alias} ({suffix})";
            projects.Add(root, label);
        }
        if (period.Start > period.End || filteredCommits.Any(c =>
            c.Day < period.Start || c.Day > period.End || !projects.ContainsKey(c.Root)))
            throw new ArgumentException(L.Text("统计范围已改变，请刷新后重试。"));
        Total = new(period.Title, filteredCommits.ToArray());
        var authors = string.Join(", ", authorEmails.Order(StringComparer.OrdinalIgnoreCase));
        Scope = string.Join(" · ", deduplicate ? L.Format($"按哈希去重，已排除 {duplicates} 条") : L.Text("按目录分别计数"),
            authors.Length == 0 ? L.Text("所有作者") : authors);
    }

    public string Project(ActivityCommit commit) => projects[commit.Root];

    public IReadOnlyList<ReportSection> Sections(bool byAuthor)
    {
        var rows = Total.Commits;
        if (!byAuthor)
        {
            var byProject = rows.ToLookup(c => c.Root, StringComparer.OrdinalIgnoreCase);
            if (GroupedProjects)
                return projects.Keys.GroupBy(root => Groups.TryGetValue(root, out var g) &&
                        !string.IsNullOrWhiteSpace(g) ? g : L.Text("未分组"), StringComparer.OrdinalIgnoreCase)
                    .Select(g => new ReportSection(g.Key, g.SelectMany(root => byProject[root])
                        .OrderByDescending(c => c.Time).ToArray())).ToArray();
            return projects.Select(p => new ReportSection(p.Value, byProject[p.Key].ToArray())).ToArray();
        }
        return rows.GroupBy(c => c.AuthorEmail.Length > 0 ? "email:" + c.AuthorEmail : "name:" + c.Author,
                StringComparer.OrdinalIgnoreCase)
            .Select(g => new ReportSection(g.First().AuthorEmail.Length > 0
                ? $"{g.First().Author} <{g.First().AuthorEmail}>" : g.First().Author, g.ToArray()))
            .OrderByDescending(g => g.Commits.Count).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public Task SaveAsync(string path, bool byAuthor, bool csv, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            if (!Path.GetExtension(path).Equals(csv ? ".csv" : ".md", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(L.Text("请选择与报告格式匹配的文件扩展名。"));
            var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            var temp = Path.Combine(folder, $".fluentgit-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(csv)) { NewLine = "\r\n" })
                {
                    var sections = Sections(byAuthor);
                    if (csv) WriteCsv(writer, sections, cancellationToken);
                    else WriteMarkdown(writer, sections, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }, cancellationToken);

    private void WriteMarkdown(TextWriter output, IReadOnlyList<ReportSection> sections, CancellationToken token)
    {
        output.WriteLine($"# {Md(Period.Title)} · {Dates}");
        if (Cover.Length > 0)
            foreach (var line in Cover.ReplaceLineEndings("\n").Split('\n'))
                output.WriteLine("\n" + Md(line));
        output.WriteLine();
        output.WriteLine(Total.Summary);
        output.WriteLine();
        output.WriteLine(Md(Scope));
        output.WriteLine();
        output.WriteLine(L.Text("仓库") + " · " + string.Join(", ", projects.Values.Select(Md)));
        output.WriteLine();
        output.WriteLine(L.Text("行数仅计算文本改动，跳过合并提交和二进制文件。"));
        foreach (var section in sections)
        {
            token.ThrowIfCancellationRequested();
            output.WriteLine();
            output.WriteLine($"## {Md(section.Name)}");
            output.WriteLine();
            output.WriteLine(section.Summary);
            output.WriteLine();
            foreach (var commit in section.Commits)
            {
                token.ThrowIfCancellationRequested();
                output.WriteLine($"- {Md(commit.Subject)}");
                output.WriteLine($"  - {Md(Project(commit))} · {Md(commit.Author)} · {Md(commit.AuthorEmail)} · {Timestamp(commit)}");
                output.WriteLine($"  - +{commit.AddedLines} / -{commit.DeletedLines} · `{Md(commit.Hash)}`");
            }
        }
    }

    private void WriteCsv(TextWriter output, IReadOnlyList<ReportSection> sections, CancellationToken token)
    {
        output.WriteLine(string.Join(',', L.Text("提交时间"), L.Text("仓库"), L.Text("作者"), L.Text("作者邮箱"),
            L.Text("提交说明"), L.Text("新增行数"), L.Text("删除行数"), L.Text("哈希")) +
            (GroupedProjects ? "," + L.Text("项目组") : ""));
        foreach (var section in sections)
            foreach (var commit in section.Commits)
            {
                token.ThrowIfCancellationRequested();
                output.WriteLine(string.Join(',', Csv(Timestamp(commit)), Csv(Project(commit)), Csv(commit.Author),
                    Csv(commit.AuthorEmail), Csv(commit.Subject), commit.AddedLines.ToString(CultureInfo.InvariantCulture),
                    commit.DeletedLines.ToString(CultureInfo.InvariantCulture), Csv(commit.Hash)) +
                    (GroupedProjects ? "," + Csv(Groups.GetValueOrDefault(commit.Root, L.Text("未分组"))) : ""));
            }
    }

    private static string Timestamp(ActivityCommit c) => c.Time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static string Csv(string text)
    {
        // Spreadsheet applications can execute even quoted cells as formulas.
        var first = text.AsSpan().TrimStart();
        var protect = !first.IsEmpty && "=+-@＝＋－＠".Contains(first[0]);
        return "\"" + (protect ? "'" : "") + text.Replace("\"", "\"\"") + "\"";
    }

    private static string Md(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var ch in text.ReplaceLineEndings(" "))
        {
            if ("\\`*_{}[]<>|~!".Contains(ch)) result.Append('\\');
            result.Append(ch);
        }
        return result.ToString();
    }
}
