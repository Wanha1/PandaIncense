using System.Data;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml.Linq;
using DeskWorkbench.Models;

namespace DeskWorkbench.Services;

public sealed record ExcelSheetPreview(string SheetName, DataTable Table, bool Truncated);

/// <summary>
/// Zero-dependency OpenXML / ZIP / Directory parser for PandaIncense built-in Space preview (v3.9.0).
/// Uses only .NET built-in ZipArchive + XDocument so single-file EXE stays ~1.3 MB.
/// </summary>
public static class DocumentPreviewParser
{
    private static readonly XNamespace NsSpreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace NsWord = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace NsDrawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public static List<ExcelSheetPreview> ParseExcel(string path, int maxSheets = 6, int maxRows = 120, int maxCols = 24)
    {
        var sheets = new List<ExcelSheetPreview>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var sharedStrings = ReadSharedStrings(zip);
        var targets = ResolveWorkbookSheetTargets(zip, maxSheets);

        foreach (var (sheetName, entryPath) in targets)
        {
            var entry = zip.GetEntry(entryPath);
            if (entry == null) continue;

            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            var rowsData = new List<Dictionary<int, string>>();
            int maxColIndex = -1;
            bool truncated = false;

            foreach (var rowEl in doc.Descendants(NsSpreadsheet + "row"))
            {
                if (rowsData.Count >= maxRows)
                {
                    truncated = true;
                    break;
                }

                var rowDict = new Dictionary<int, string>();
                int fallbackCol = 0;
                foreach (var cEl in rowEl.Elements(NsSpreadsheet + "c"))
                {
                    string? refAttr = (string?)cEl.Attribute("r");
                    int colIdx = !string.IsNullOrEmpty(refAttr) ? ParseColumnIndex(refAttr) : fallbackCol;
                    fallbackCol = colIdx + 1;
                    if (colIdx < 0 || colIdx >= maxCols)
                    {
                        if (colIdx >= maxCols) truncated = true;
                        continue;
                    }

                    string val = ExtractCellValue(cEl, sharedStrings);
                    if (!string.IsNullOrEmpty(val))
                    {
                        rowDict[colIdx] = val;
                        if (colIdx > maxColIndex) maxColIndex = colIdx;
                    }
                }
                rowsData.Add(rowDict);
            }

            // Trim trailing completely empty rows so Excel preview doesn't show blank space at bottom
            while (rowsData.Count > 0 && rowsData[^1].Count == 0)
            {
                rowsData.RemoveAt(rowsData.Count - 1);
            }

            int colCount = Math.Clamp(maxColIndex + 1, 1, maxCols);
            var dt = new DataTable(sheetName);
            for (int c = 0; c < colCount; c++)
            {
                dt.Columns.Add(ColumnIndexToName(c), typeof(string));
            }

            foreach (var rd in rowsData)
            {
                var dr = dt.NewRow();
                for (int c = 0; c < colCount; c++)
                {
                    dr[c] = rd.TryGetValue(c, out var v) ? v : string.Empty;
                }
                dt.Rows.Add(dr);
            }

            sheets.Add(new ExcelSheetPreview(sheetName, dt, truncated));
        }

        return sheets;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry == null) return list;

        try
        {
            using var stream = ssEntry.Open();
            var doc = XDocument.Load(stream);
            foreach (var si in doc.Descendants(NsSpreadsheet + "si"))
            {
                var sb = new StringBuilder();
                foreach (var t in si.Descendants(NsSpreadsheet + "t"))
                {
                    sb.Append(t.Value);
                }
                list.Add(sb.ToString());
            }
        }
        catch { }
        return list;
    }

    private static List<(string Name, string EntryPath)> ResolveWorkbookSheetTargets(ZipArchive zip, int maxSheets)
    {
        var result = new List<(string, string)>();
        var wbEntry = zip.GetEntry("xl/workbook.xml");
        var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (wbEntry == null || relsEntry == null)
        {
            foreach (var e in zip.Entries.Where(x => Regex.IsMatch(x.FullName, @"^xl/worksheets/sheet\d+\.xml$", RegexOptions.IgnoreCase)).Take(maxSheets))
            {
                result.Add((Path.GetFileNameWithoutExtension(e.FullName), e.FullName));
            }
            return result;
        }

        var relMap = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var rs = relsEntry.Open())
        {
            var rDoc = XDocument.Load(rs);
            foreach (var rel in rDoc.Descendants().Where(x => x.Name.LocalName == "Relationship"))
            {
                string? id = (string?)rel.Attribute("Id");
                string? target = (string?)rel.Attribute("Target");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(target)) continue;
                string normalized = target.TrimStart('/').Replace('\\', '/');
                if (!normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    normalized = "xl/" + normalized;
                relMap[id] = normalized;
            }
        }

        using (var ws = wbEntry.Open())
        {
            var wDoc = XDocument.Load(ws);
            foreach (var sEl in wDoc.Descendants(NsSpreadsheet + "sheet"))
            {
                if (result.Count >= maxSheets) break;
                string name = (string?)sEl.Attribute("name") ?? $"Sheet{result.Count + 1}";
                string? rId = (string?)sEl.Attribute(NsRel + "id");
                if (!string.IsNullOrEmpty(rId) && relMap.TryGetValue(rId, out var target))
                {
                    result.Add((name, target));
                }
            }
        }
        return result;
    }

    private static string ExtractCellValue(XElement cell, List<string> sharedStrings)
    {
        string type = (string?)cell.Attribute("t") ?? string.Empty;
        if (type == "inlineStr")
        {
            var sb = new StringBuilder();
            foreach (var t in cell.Descendants(NsSpreadsheet + "t")) sb.Append(t.Value);
            return sb.ToString();
        }

        string raw = cell.Element(NsSpreadsheet + "v")?.Value ?? string.Empty;
        if (string.IsNullOrEmpty(raw)) return string.Empty;

        if (type == "s" && int.TryParse(raw, out int idx) && idx >= 0 && idx < sharedStrings.Count)
            return sharedStrings[idx];
        if (type == "b")
            return raw == "1" ? "TRUE" : "FALSE";
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
        {
            // Tidy floating-point display noise like 123.450000000001
            return Math.Abs(d - Math.Round(d)) < 1e-10 ? Math.Round(d).ToString("0") : d.ToString("0.####");
        }
        return raw;
    }

    private static int ParseColumnIndex(string cellRef)
    {
        int col = 0;
        bool hasLetter = false;
        foreach (char ch in cellRef)
        {
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
            }
            else break;
        }
        return hasLetter ? col - 1 : -1;
    }

    private static string ColumnIndexToName(int index)
    {
        string name = string.Empty;
        int n = index + 1;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            name = (char)('A' + rem) + name;
            n = (n - 1) / 26;
        }
        return name;
    }

    public static string ParseWord(string path, int maxChars = 40000)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null) return "未找到 Word 正文内容（word/document.xml）";

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        var body = doc.Descendants(NsWord + "body").FirstOrDefault();
        if (body == null) return string.Empty;

        var sb = new StringBuilder();
        foreach (var el in body.Elements())
        {
            if (sb.Length >= maxChars)
            {
                sb.AppendLine("\n... (文档较长，仅快速预览前 40,000 字，按 Enter 用 Word/WPS 查看完整排版)");
                break;
            }

            if (el.Name == NsWord + "p")
            {
                string line = string.Concat(el.Descendants(NsWord + "t").Select(t => t.Value));
                sb.AppendLine(line);
            }
            else if (el.Name == NsWord + "tbl")
            {
                sb.AppendLine("── 表格 ──");
                foreach (var tr in el.Elements(NsWord + "tr"))
                {
                    var cells = tr.Elements(NsWord + "tc")
                        .Select(tc => string.Concat(tc.Descendants(NsWord + "t").Select(t => t.Value)).Trim());
                    sb.AppendLine(string.Join("  |  ", cells));
                }
                sb.AppendLine("──────────");
            }
        }
        return sb.Length > 0 ? sb.ToString() : "（文档为空或仅包含图片对象）";
    }

    /// <summary>
    /// Parses a .docx file into a styled WPF FlowDocument with real bordered tables,
    /// gridSpan column merging, heading emphasis, and dark/light theme colors (~40ms, zero Office cold-start).
    /// </summary>
    public static FlowDocument BuildWordFlowDocument(string path, bool darkTheme, int maxBlocks = 260)
    {
        var doc = new FlowDocument
        {
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 13.0,
            PagePadding = new Thickness(18, 14, 18, 18),
            LineHeight = 22.0,
            ColumnWidth = double.PositiveInfinity
        };

        var textBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromRgb(0xEC, 0xF0, 0xF5) : System.Windows.Media.Color.FromRgb(0x1E, 0x29, 0x3B));
        var headingBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromRgb(0xF5, 0xC4, 0x51) : System.Windows.Media.Color.FromRgb(0x0F, 0x17, 0x2A));
        var mutedBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8) : System.Windows.Media.Color.FromRgb(0x64, 0x74, 0x8B));
        var borderBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromArgb(0x55, 0x94, 0xA3, 0xB8) : System.Windows.Media.Color.FromArgb(0x66, 0x64, 0x74, 0x8B));
        var headerBgBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromArgb(0x38, 0x22, 0xD3, 0xEE) : System.Windows.Media.Color.FromArgb(0x22, 0x02, 0x84, 0xC7));
        var altRowBgBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0x0A, 0x00, 0x00, 0x00));
        textBrush.Freeze(); headingBrush.Freeze(); mutedBrush.Freeze(); borderBrush.Freeze(); headerBgBrush.Freeze(); altRowBgBrush.Freeze();

        doc.Foreground = textBrush;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null)
        {
            doc.Blocks.Add(new Paragraph(new Run("未找到 Word 正文内容（word/document.xml）")) { Foreground = mutedBrush });
            return doc;
        }

        using var stream = entry.Open();
        var xDoc = XDocument.Load(stream);
        var body = xDoc.Descendants(NsWord + "body").FirstOrDefault();
        if (body == null) return doc;

        int blocks = 0;
        foreach (var el in body.Elements())
        {
            if (blocks++ >= maxBlocks)
            {
                doc.Blocks.Add(new Paragraph(new Run("... 文档内容较长，仅快速渲染前部章节。点右上角「📄 原版排版」或按 Enter 查看完整文档。"))
                {
                    Foreground = mutedBrush,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 12, 0, 0)
                });
                break;
            }

            if (el.Name == NsWord + "p")
            {
                string text = string.Concat(el.Descendants(NsWord + "t").Select(t => t.Value)).TrimEnd();
                if (string.IsNullOrWhiteSpace(text)) continue;

                string? styleVal = (string?)el.Element(NsWord + "pPr")?.Element(NsWord + "pStyle")?.Attribute(NsWord + "val");
                bool isBoldRun = el.Descendants(NsWord + "rPr").Any(r => r.Element(NsWord + "b") != null)
                                 && text.Length <= 48;
                bool isHeading = (!string.IsNullOrEmpty(styleVal) && (styleVal.Contains("Heading", StringComparison.OrdinalIgnoreCase)
                                                                      || styleVal.Contains("Title", StringComparison.OrdinalIgnoreCase)
                                                                      || styleVal.Contains("标题", StringComparison.OrdinalIgnoreCase)))
                                 || isBoldRun;

                var p = new Paragraph(new Run(text))
                {
                    Margin = isHeading ? new Thickness(0, 10, 0, 4) : new Thickness(0, 1.5, 0, 3),
                    FontSize = isHeading ? 14.5 : 12.6,
                    FontWeight = isHeading ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isHeading ? headingBrush : textBrush
                };
                doc.Blocks.Add(p);
            }
            else if (el.Name == NsWord + "tbl")
            {
                var table = BuildWordTable(el, textBrush, borderBrush, headerBgBrush, altRowBgBrush);
                if (table != null) doc.Blocks.Add(table);
            }
        }

        if (doc.Blocks.Count == 0)
        {
            doc.Blocks.Add(new Paragraph(new Run("（文档为空或仅包含图片对象，可点右上角「📄 原版排版」查看）")) { Foreground = mutedBrush });
        }
        return doc;
    }

    private static Table? BuildWordTable(
        XElement tblEl,
        System.Windows.Media.Brush textBrush,
        System.Windows.Media.Brush borderBrush,
        System.Windows.Media.Brush headerBgBrush,
        System.Windows.Media.Brush altRowBgBrush)
    {
        var trList = tblEl.Elements(NsWord + "tr").Take(60).ToList();
        if (trList.Count == 0) return null;

        int maxCols = 1;
        foreach (var tr in trList)
        {
            int rowCols = 0;
            foreach (var tc in tr.Elements(NsWord + "tc"))
            {
                int span = 1;
                string? gs = (string?)tc.Element(NsWord + "tcPr")?.Element(NsWord + "gridSpan")?.Attribute(NsWord + "val");
                if (int.TryParse(gs, out int parsedSpan) && parsedSpan > 1) span = Math.Min(parsedSpan, 24);
                rowCols += span;
            }
            if (rowCols > maxCols) maxCols = rowCols;
        }
        maxCols = Math.Clamp(maxCols, 1, 20);

        var table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 6, 0, 10),
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0.75)
        };
        for (int c = 0; c < maxCols; c++) table.Columns.Add(new TableColumn());

        var rg = new TableRowGroup();
        for (int r = 0; r < trList.Count; r++)
        {
            var row = new TableRow
            {
                Background = r == 0 ? headerBgBrush : (r % 2 == 1 ? altRowBgBrush : System.Windows.Media.Brushes.Transparent)
            };

            int colUsed = 0;
            foreach (var tc in trList[r].Elements(NsWord + "tc"))
            {
                if (colUsed >= maxCols) break;
                int span = 1;
                string? gs = (string?)tc.Element(NsWord + "tcPr")?.Element(NsWord + "gridSpan")?.Attribute(NsWord + "val");
                if (int.TryParse(gs, out int parsedSpan) && parsedSpan > 1) span = Math.Min(parsedSpan, maxCols - colUsed);

                var paraTexts = tc.Elements(NsWord + "p")
                    .Select(p => string.Concat(p.Descendants(NsWord + "t").Select(t => t.Value)).Trim())
                    .Where(s => s.Length > 0);
                string cellText = string.Join("\n", paraTexts);

                var cell = new TableCell(new Paragraph(new Run(cellText))
                {
                    Margin = new Thickness(0),
                    FontSize = 11.4,
                    LineHeight = 16.5,
                    FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = textBrush
                })
                {
                    ColumnSpan = span,
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(6, 4, 6, 4)
                };
                row.Cells.Add(cell);
                colUsed += span;
            }
            rg.Rows.Add(row);
        }
        table.RowGroups.Add(rg);
        return table;
    }

    public static string ParsePowerPoint(string path, int maxSlides = 40)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var slideEntries = zip.Entries
            .Select(e =>
            {
                var m = Regex.Match(e.FullName, @"^ppt/slides/slide(\d+)\.xml$", RegexOptions.IgnoreCase);
                return m.Success ? (Entry: e, Num: int.Parse(m.Groups[1].Value)) : (Entry: null!, Num: -1);
            })
            .Where(x => x.Num > 0)
            .OrderBy(x => x.Num)
            .Take(maxSlides)
            .ToList();

        if (slideEntries.Count == 0) return "未检测到幻灯片文字内容";

        var sb = new StringBuilder();
        foreach (var (entry, num) in slideEntries)
        {
            sb.AppendLine($"═══ 第 {num} 页 ═══");
            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            foreach (var p in doc.Descendants(NsDrawing + "p"))
            {
                string line = string.Concat(p.Descendants(NsDrawing + "t").Select(t => t.Value)).Trim();
                if (!string.IsNullOrEmpty(line)) sb.AppendLine(line);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ParseZipArchive(string path, int maxEntries = 250)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var all = zip.Entries.ToList();
        long totalUncompressed = all.Sum(e => e.Length);
        var sb = new StringBuilder();
        sb.AppendLine($"压缩包共 {all.Count} 项  ·  解压总大小约 {FileEntry.FormatFileSize(totalUncompressed)}");
        sb.AppendLine(new string('─', 64));

        foreach (var e in all.Take(maxEntries))
        {
            bool isDir = string.IsNullOrEmpty(e.Name);
            string tag = isDir ? "[目录]" : $"{FileEntry.FormatFileSize(e.Length),9}";
            sb.AppendLine($"{tag}  {e.LastWriteTime:yyyy-MM-dd HH:mm}  {e.FullName}");
        }
        if (all.Count > maxEntries)
        {
            sb.AppendLine($"\n... 其余 {all.Count - maxEntries} 项已省略");
        }
        return sb.ToString();
    }

    public static string ParseDirectory(string path, int maxEntries = 100)
    {
        var sb = new StringBuilder();
        var dirs = new List<DirectoryInfo>();
        var files = new List<FileInfo>();

        try { dirs = Directory.EnumerateDirectories(path).Select(d => new DirectoryInfo(d)).OrderByDescending(d => d.LastWriteTime).ToList(); }
        catch { }
        try { files = Directory.EnumerateFiles(path).Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime).ToList(); }
        catch { }

        sb.AppendLine($"共 {dirs.Count} 个子文件夹，{files.Count} 个文件");
        sb.AppendLine(new string('─', 64));

        int shown = 0;
        foreach (var d in dirs)
        {
            if (shown++ >= maxEntries) break;
            sb.AppendLine($"   [文件夹]  {d.LastWriteTime:yyyy-MM-dd HH:mm}  {d.Name}");
        }
        foreach (var f in files)
        {
            if (shown++ >= maxEntries) break;
            sb.AppendLine($"{FileEntry.FormatFileSize(f.Length),10}  {f.LastWriteTime:yyyy-MM-dd HH:mm}  {f.Name}");
        }
        if (dirs.Count + files.Count > maxEntries)
        {
            sb.AppendLine($"\n... 其余 {dirs.Count + files.Count - maxEntries} 项已省略");
        }
        return sb.ToString();
    }
}
