using System.IO.Compression;
using System.Xml.Linq;
using FluentGit.Core;

internal static partial class Program
{
    private static async Task WorkbookAsync(string scratch)
    {
        var dir = Directory.CreateDirectory(Path.Combine(scratch, "workbook"));
        string path = Path.Combine(dir.FullName, "导出.xlsx");
        string a = Path.Combine(dir.FullName, "private-a"), b = Path.Combine(dir.FullName, "private-b");
        var projects = new Dictionary<string, string> { [a] = "@甲", [b] = "乙" };
        var period = new ReportPeriod("周报", new(2024, 2, 28), new(2024, 3, 1));
        const string subject = "=SUM(1,2) <标记> & \"引号\" 🚀";
        var report = new ActivityReport(period, [
            new(a, new string('1', 40), "Alice", subject, new(2024, 2, 28, 21, 2, 3, TimeSpan.FromHours(8)))
                { AuthorEmail = "alice@example.com", AddedLines = 4, DeletedLines = 2 },
            new(b, new string('2', 40), "Bob", "控制符\u0002", new(2024, 3, 1, 7, 0, 0, TimeSpan.Zero))
                { AddedLines = 3 }
        ], projects, [], false, 0)
        {
            GroupedProjects = true, Cover = "+封面\n第二行", Groups = new Dictionary<string, string> { [a] = "固件", [b] = "固件" }
        };
        await ActivityWorkbook.SaveAsync(report, path, false);
        XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace c = "http://schemas.openxmlformats.org/drawingml/2006/chart";
        static XElement Cell(XDocument sheet, string id) =>
            sheet.Descendants(sheet.Root!.Name.Namespace + "c").Single(x => (string?)x.Attribute("r") == id);
        static XDocument Load(ZipArchive archive, string name)
        {
            using var part = archive.GetEntry(name)!.Open();
            return XDocument.Load(part);
        }

        using (var archive = ZipFile.OpenRead(path))
        {
            var summary = Load(archive, "xl/worksheets/sheet1.xml");
            var detail = Load(archive, "xl/worksheets/sheet2.xml");
            var daily = Load(archive, "xl/worksheets/sheet3.xml");
            var chart = Load(archive, "xl/charts/chart1.xml");
            Check(Cell(summary, "A2").Value == report.Cover && Cell(summary, "A8").Value == "固件" &&
                Cell(summary, "B8").Value == "2" && Cell(summary, "C7").Value == "7" && Cell(summary, "D7").Value == "2" &&
                !summary.Descendants(s + "f").Any(), "Excel cover and grouped totals match the preview");
            Check(Cell(detail, "E3").Value == subject && Cell(detail, "E2").Value == "控制符\uFFFD" &&
                Cell(detail, "B3").Value == "@甲" && Cell(detail, "H2").Value == new string('2', 40) && Cell(detail, "I2").Value == "固件" &&
                !detail.Descendants(s + "f").Any() && !detail.ToString().Contains(dir.FullName) &&
                (string?)Cell(detail, "E3").Attribute("t") == "inlineStr",
                "Excel writes formula-like text, Unicode and XML characters safely without local paths");
            Check(Cell(daily, "A3").Value == "2024-02-29" && Cell(daily, "B3").Value == "0" &&
                Cell(daily, "C2").Value == "4" && Cell(daily, "C4").Value == "3" &&
                chart.Descendants(c + "f").Any(f => f.Value.EndsWith("!$B$2:$B$4")) &&
                summary.Descendants(s + "drawing").Any(), "Excel daily chart includes missing days and leap days");
        }

        await ActivityWorkbook.SaveAsync(report, path, true);
        using (var archive = ZipFile.OpenRead(path))
        {
            var summary = Load(archive, "xl/worksheets/sheet1.xml");
            Check(Cell(summary, "A8").Value == "Alice <alice@example.com>" && Cell(summary, "A9").Value == "Bob",
                "Excel author grouping overrides project groups");
        }
        var md = Path.Combine(dir.FullName, "activity.md");
        var csv = Path.Combine(dir.FullName, "activity.csv");
        report.Cover = report.RenderTemplate("{period} [{projects}] {commits} +{added}/-{deleted}");
        Check(report.Cover == "2024-02-28 – 2024-03-01 [2] 2 +7/-2", "report template uses filtered project and line totals");
        await report.SaveAsync(md, false, false);
        await report.SaveAsync(csv, false, true);
        Check(File.ReadAllText(md).Contains("## 固件") && File.ReadAllText(md).Contains("+7/-2") &&
            File.ReadAllLines(csv).Skip(1).All(row => row.EndsWith("\"固件\"")), "grouped Markdown and CSV use the same project groups");
        var previous = File.ReadAllBytes(path);
        await ExpectAsync<OperationCanceledException>(() => ActivityWorkbook.SaveAsync(report, path, true, new CancellationToken(true)));
        await ExpectAsync<ArgumentException>(() => ActivityWorkbook.SaveAsync(report, path + ".csv", false));
        report.Cover = new string('X', 32768);
        await ExpectAsync<ArgumentException>(() => ActivityWorkbook.SaveAsync(report, path, true));
        Check(previous.SequenceEqual(File.ReadAllBytes(path)) && !dir.GetFiles("*.tmp").Any(),
            "Excel leaves the old workbook intact on cancellation, size limit or invalid extension");
    }
}
