using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace FluentGit.Core;

// Streaming SpreadsheetML keeps even a full-year report independent of Office and optional SDKs.
public static class ActivityWorkbook
{
    private const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const int MaxRows = 1_048_576;
    private static ArgumentException TooLarge() =>
        new(L.Text("数据超过 Excel 的行数或单元格长度限制，请缩小范围或导出 CSV。"));

    public static Task SaveAsync(ActivityReport report, string path, bool byAuthor, CancellationToken token = default)
        => Task.Run(() =>
        {
            if (!Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(L.Text("请选择与报告格式匹配的文件扩展名。"));
            var days = report.Period.End.DayNumber - report.Period.Start.DayNumber + 1;
            if (report.Total.Commits.Count >= MaxRows || days >= MaxRows) throw TooLarge();
            var destination = Path.GetFullPath(path);
            var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".fluentgit-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    string overview = L.Text("工作报告"), detail = L.Text("提交记录"), trend = L.Text("每日趋势");
                    WritePackage(archive, overview, detail, trend);
                    var sections = report.Sections(byAuthor);
                    using (var summary = new Table(archive, 1, 7, 38, 15, 15, 15))
                    {
                        summary.Row(1, $"{report.Period.Title}   ·   {report.Dates}");
                        summary.Row(2, report.Cover);
                        summary.Row(2, report.Scope);
                        summary.Row(2, L.Text("行数仅计算文本改动，跳过合并提交和二进制文件。"));
                        summary.Row(0);
                        summary.Row(1, byAuthor ? L.Text("作者") : report.GroupedProjects ? L.Text("项目组") : L.Text("仓库"),
                            L.Text("提交次数"), L.Text("新增行数"), L.Text("删除行数"));
                        summary.Row(3, L.Text("合计"), report.Total.Commits.Count, report.Total.Added, report.Total.Deleted);
                        foreach (var section in sections)
                        {
                            token.ThrowIfCancellationRequested();
                            summary.Row(0, section.Name, section.Commits.Count, section.Added, section.Deleted);
                        }
                    }

                    using (var table = new Table(archive, 2, 1, 30, 26, 23, 32, 72, 15, 15, 45, 25))
                    {
                        table.Row(1, L.Text("提交时间"), L.Text("仓库"), L.Text("作者"), L.Text("作者邮箱"),
                            L.Text("提交说明"), L.Text("新增行数"), L.Text("删除行数"), L.Text("哈希"), L.Text("项目组"));
                        foreach (var section in sections)
                            foreach (var commit in section.Commits)
                            {
                                token.ThrowIfCancellationRequested();
                                table.Row(0, commit.Time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
                                    report.Project(commit), commit.Author, commit.AuthorEmail, commit.Subject,
                                    commit.AddedLines, commit.DeletedLines, commit.Hash,
                                    report.Groups.TryGetValue(commit.Root, out var group) && !string.IsNullOrWhiteSpace(group)
                                        ? group : L.Text("未分组"));
                            }
                    }

                    var rows = report.Total.Commits.ToLookup(c => c.Day);
                    using (var table = new Table(archive, 3, 1, 22, 18, 18, 18))
                    {
                        table.Row(1, L.Text("日期"), L.Text("提交次数"), L.Text("新增行数"), L.Text("删除行数"));
                        for (var i = 0; i < days; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            var day = report.Period.Start.AddDays(i);
                            var group = rows[day];
                            table.Row(0, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), group.Count(),
                                group.Sum(c => c.AddedLines), group.Sum(c => c.DeletedLines));
                        }
                    }
                    WriteChart(archive, trend, days);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp, destination, overwrite: true);
            }
            finally { File.Delete(temp); }
        }, token);

    private sealed class Table : IDisposable
    {
        private readonly XmlWriter writer;
        private readonly bool overview;
        private readonly char last;
        private int row;

        public Table(ZipArchive archive, int sheet, int frozen, params int[] widths)
        {
            overview = sheet == 1;
            last = (char)('A' + widths.Length - 1);
            writer = XmlWriter.Create(archive.CreateEntry($"xl/worksheets/sheet{sheet}.xml").Open(),
                new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = true, NewLineHandling = NewLineHandling.Entitize });
            writer.WriteStartElement("worksheet", Sheet);
            writer.WriteRaw($"""
                <sheetViews><sheetView workbookViewId="0" showGridLines="{(overview ? 0 : 1)}">
                <pane ySplit="{frozen}" topLeftCell="A{frozen + 1}" activePane="bottomLeft" state="frozen"/>
                </sheetView></sheetViews>
                <sheetFormatPr defaultRowHeight="18"/><cols>
                """);
            for (int i = 0; i < widths.Length; i++)
                writer.WriteRaw($"""<col min="{i + 1}" max="{i + 1}" width="{widths[i]}" customWidth="1"/>""");
            writer.WriteRaw("</cols>");
            writer.WriteStartElement("sheetData", Sheet);
        }

        public void Row(int style, params object[] values)
        {
            if (++row > MaxRows) throw TooLarge();
            string index = row.ToString(CultureInfo.InvariantCulture);
            writer.WriteStartElement("row", Sheet);
            writer.WriteAttributeString("r", index);
            if (style is 1 or 2)
            {
                writer.WriteAttributeString("ht", style == 1 ? "25" : overview && row == 2 ? "62" : "34");
                writer.WriteAttributeString("customHeight", "1");
            }
            for (int i = 0; i < values.Length; i++)
            {
                writer.WriteStartElement("c", Sheet);
                writer.WriteAttributeString("r", (char)('A' + i) + index);
                writer.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
                if (values[i] is string value)
                {
                    // User-controlled values are always inline text, even if they start with =, +, - or @.
                    writer.WriteAttributeString("t", "inlineStr");
                    writer.WriteStartElement("is", Sheet);
                    writer.WriteStartElement("t", Sheet);
                    writer.WriteAttributeString("xml", "space", null, "preserve");
                    writer.WriteString(Clean(value));
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                }
                else writer.WriteElementString("v", Sheet, Convert.ToString(values[i], CultureInfo.InvariantCulture));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        private static string Clean(string text)
        {
            if (text.Length > 32767) throw TooLarge();
            StringBuilder? result = null;
            for (int i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (ch == '_' && i + 6 < text.Length && text[i + 1] == 'x' && text[i + 6] == '_' &&
                    text.AsSpan(i + 2, 4).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
                {
                    // Protect literal Excel escape sequences, such as "_x000A_", from being decoded.
                    (result ??= new StringBuilder(text[..i])).Append("_x005F_");
                }
                else if (char.IsSurrogatePair(text, i))
                {
                    result?.Append(ch).Append(text[i + 1]);
                    i++;
                }
                else if (!XmlConvert.IsXmlChar(ch))
                    (result ??= new StringBuilder(text[..i])).Append('\uFFFD');
                else result?.Append(ch);
            }
            return result?.ToString() ?? text;
        }

        public void Dispose()
        {
            writer.WriteEndElement();
            if (overview)
            {
                writer.WriteRaw("""
                    <mergeCells count="4"><mergeCell ref="A1:D1"/><mergeCell ref="A2:D2"/>
                    <mergeCell ref="A3:D3"/><mergeCell ref="A4:D4"/></mergeCells>
                    """);
                writer.WriteStartElement("drawing", Sheet);
                writer.WriteAttributeString("r", "id", Rel, "rId1");
                writer.WriteEndElement();
            }
            else if (row > 1) writer.WriteRaw($"""<autoFilter ref="A1:{last}{row}"/>""");
            writer.WriteEndElement();
            writer.Dispose();
        }
    }

    private static void Part(ZipArchive archive, string path, string xml)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open(), new UTF8Encoding(false));
        writer.Write(xml);
    }

    private static void WritePackage(ZipArchive archive, string overview, string detail, string trend)
    {
        const string mime = "application/vnd.openxmlformats-officedocument";
        Part(archive, "[Content_Types].xml", $"""
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Default Extension="xml" ContentType="application/xml"/>
            <Override PartName="/xl/workbook.xml" ContentType="{mime}.spreadsheetml.sheet.main+xml"/>
            <Override PartName="/xl/styles.xml" ContentType="{mime}.spreadsheetml.styles+xml"/>
            <Override PartName="/xl/worksheets/sheet1.xml" ContentType="{mime}.spreadsheetml.worksheet+xml"/>
            <Override PartName="/xl/worksheets/sheet2.xml" ContentType="{mime}.spreadsheetml.worksheet+xml"/>
            <Override PartName="/xl/worksheets/sheet3.xml" ContentType="{mime}.spreadsheetml.worksheet+xml"/>
            <Override PartName="/xl/drawings/drawing1.xml" ContentType="{mime}.drawing+xml"/>
            <Override PartName="/xl/charts/chart1.xml" ContentType="{mime}.drawingml.chart+xml"/>
            </Types>
            """);
        void Relationships(string path, params (string Type, string Target)[] links)
        {
            var xml = new StringBuilder("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
            foreach (var (i, (type, target)) in links.Index())
                xml.Append($"""<Relationship Id="rId{i + 1}" Type="{Rel}/{type}" Target="{target}"/>""");
            Part(archive, path, xml.Append("</Relationships>").ToString());
        }
        Relationships("_rels/.rels", ("officeDocument", "xl/workbook.xml"));
        Relationships("xl/_rels/workbook.xml.rels", ("worksheet", "worksheets/sheet1.xml"),
            ("worksheet", "worksheets/sheet2.xml"), ("worksheet", "worksheets/sheet3.xml"), ("styles", "styles.xml"));
        Relationships("xl/worksheets/_rels/sheet1.xml.rels", ("drawing", "../drawings/drawing1.xml"));
        Relationships("xl/drawings/_rels/drawing1.xml.rels", ("chart", "../charts/chart1.xml"));

        // Sheet names come exclusively from the built-in translations. No user input enters chart references.
        Part(archive, "xl/workbook.xml", $"""
            <workbook xmlns="{Sheet}" xmlns:r="{Rel}">
              <bookViews><workbookView activeTab="0"/></bookViews>
              <sheets>
                <sheet name="{overview}" sheetId="1" r:id="rId1"/>
                <sheet name="{detail}" sheetId="2" r:id="rId2"/>
                <sheet name="{trend}" sheetId="3" r:id="rId3"/>
              </sheets>
            </workbook>
            """);
        Part(archive, "xl/styles.xml", $"""
            <styleSheet xmlns="{Sheet}">
            <fonts count="2">
              <font><sz val="11"/><color rgb="FF21354B"/><name val="Calibri"/></font>
              <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
            </fonts>
            <fills count="4">
              <fill><patternFill patternType="none"/></fill>
              <fill><patternFill patternType="gray125"/></fill>
              <fill><patternFill patternType="solid"><fgColor rgb="FF145978"/><bgColor indexed="64"/></patternFill></fill>
              <fill><patternFill patternType="solid"><fgColor rgb="FFDBF3EE"/><bgColor indexed="64"/></patternFill></fill>
            </fills>
            <borders count="1"><border/></borders>
            <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
            <cellXfs count="4">
              <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
              <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment vertical="center"/></xf>
              <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf>
              <xf numFmtId="0" fontId="0" fillId="3" borderId="0" xfId="0" applyFill="1"/>
            </cellXfs>
            <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """);
    }

    private static void WriteChart(ZipArchive archive, string trend, int days)
    {
        const string chart = "http://schemas.openxmlformats.org/drawingml/2006/chart";
        Part(archive, "xl/drawings/drawing1.xml", $"""
            <xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing"
                xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="{Rel}">
              <xdr:oneCellAnchor>
                <xdr:from><xdr:col>5</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>7</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>
                <xdr:ext cx="5500000" cy="2900000"/>
                <xdr:graphicFrame macro="">
                  <xdr:nvGraphicFramePr><xdr:cNvPr id="2" name="{trend}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>
                  <xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm>
                  <a:graphic><a:graphicData uri="{chart}"><c:chart xmlns:c="{chart}" r:id="rId1"/></a:graphicData></a:graphic>
                </xdr:graphicFrame>
                <xdr:clientData/>
              </xdr:oneCellAnchor>
            </xdr:wsDr>
            """);
        Part(archive, "xl/charts/chart1.xml", $"""
            <c:chartSpace xmlns:c="{chart}" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <c:chart>
                <c:plotArea><c:layout/>
                  <c:lineChart><c:grouping val="standard"/>
                    <c:ser><c:idx val="0"/><c:order val="0"/><c:tx><c:v>{L.Text("提交次数")}</c:v></c:tx>
                      <c:spPr><a:ln w="25400"><a:solidFill><a:srgbClr val="118878"/></a:solidFill></a:ln></c:spPr>
                      <c:marker><c:symbol val="{(days > 60 ? "none" : "circle")}"/><c:size val="5"/></c:marker>
                      <c:cat><c:strRef><c:f>'{trend}'!$A$2:$A${days + 1}</c:f></c:strRef></c:cat>
                      <c:val><c:numRef><c:f>'{trend}'!$B$2:$B${days + 1}</c:f></c:numRef></c:val>
                    </c:ser><c:axId val="1"/><c:axId val="2"/>
                  </c:lineChart>
                  <c:catAx><c:axId val="1"/><c:scaling><c:orientation val="minMax"/></c:scaling>
                    <c:axPos val="b"/><c:crossAx val="2"/><c:tickLblSkip val="{(days + 5) / 6}"/></c:catAx>
                  <c:valAx><c:axId val="2"/><c:scaling><c:orientation val="minMax"/><c:min val="0"/></c:scaling>
                    <c:axPos val="l"/><c:majorGridlines/><c:crossAx val="1"/></c:valAx>
                </c:plotArea>
                <c:legend><c:legendPos val="t"/></c:legend>
                <c:plotVisOnly val="0"/>
              </c:chart>
            </c:chartSpace>
            """);
    }
}
