using System.Data;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using DeskWorkbench.Models;

namespace DeskWorkbench.Services;

public sealed record ExcelSheetPreview(string SheetName, DataTable Table, bool Truncated);
public sealed record ExcelWorkbookPreview(List<ExcelSheetPreview> Sheets, int ActiveSheetIndex);

public sealed record WordRunModel(string Text, bool Bold, bool Italic, double FontSize, string? ColorHex, bool LineBreak);
public sealed record WordParagraphModel(TextAlignment Alignment, bool IsHeading, List<WordRunModel> Runs, List<BitmapImage> Images, string FallbackText);
public sealed record WordTableCellModel(string Text, int ColumnSpan, string? FillHex);
public sealed record WordTableModel(int MaxCols, List<List<WordTableCellModel>> Rows);
public sealed record WordBlockModel(WordParagraphModel? Paragraph, WordTableModel? Table);
public sealed record WordPreviewModel(List<WordBlockModel> Blocks, bool Truncated, string? EmptyMessage = null);

public sealed record PptSlideModel(int Number, List<string> Lines, List<BitmapImage> Images);
public sealed record PptPreviewModel(BitmapImage? CoverThumbnail, List<PptSlideModel> Slides, int TotalSlides, int ImagesCount, string? EmptyMessage = null);

/// <summary>
/// Zero-dependency OpenXML / Apple iWork / Archive / Legacy OLE2 / Directory parser for PandaIncense built-in Space preview (v3.11.0).
/// Uses only .NET 10 built-in libraries + Win11 native bsdtar so single-file EXE stays ~1.4 MB.
/// </summary>
public static class DocumentPreviewParser
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int MultiByteToWideChar(uint codePage, uint dwFlags, byte[] lpMultiByteStr, int cbMultiByte, char[]? lpWideCharStr, int cchWideChar);

    private const uint CP_ACP = 0;

    private static readonly XNamespace NsSpreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace NsWord = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace NsDrawing = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static readonly HashSet<int> BuiltInDateFmtIds = new()
    {
        14, 15, 16, 17, 18, 19, 20, 21, 22,
        27, 28, 29, 30, 31, 32, 33, 34, 35, 36,
        45, 46, 47,
        50, 51, 52, 53, 54, 55, 56, 57, 58
    };

    private static readonly string[] OleNoiseTokens =
    {
        "Root Entry", "SummaryInformation", "DocumentSummaryInformation", "CompObj",
        "WordDocument", "Microsoft", "Kingsoft", "Workbook", "PowerPoint",
        "Normal.dot", "Times New Roman", "Calibri", "Cambria", "Arial",
        "MSWordDoc", "ObjectPool", "Data", "1Table", "0Table", "WpsCustomData"
    };

    public static string DetectFileContainerKind(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buf = new byte[8192];
            int n = fs.Read(buf, 0, buf.Length);
            if (n < 4) return "OTHER";
            if (buf[0] == 0x50 && buf[1] == 0x4B && buf[2] == 0x03 && buf[3] == 0x04) return "ZIP";
            if (buf[0] == 0xD0 && buf[1] == 0xCF && buf[2] == 0x11 && buf[3] == 0xE0)
            {
                if (ContainsMarkerAsciiOrUtf16(buf, n, "EncryptedPackage") ||
                    ContainsMarkerAsciiOrUtf16(buf, n, "EncryptionInfo"))
                {
                    return "OLE2_ENCRYPTED";
                }
                return "OLE2";
            }

            string head = DecodeLeadingTextForSniff(buf, n).TrimStart();
            if (head.Length > 0)
            {
                if (head.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<table", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<head", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<meta", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<style", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<tr", StringComparison.OrdinalIgnoreCase) ||
                    head.StartsWith("<div", StringComparison.OrdinalIgnoreCase))
                {
                    return "HTML";
                }
                if (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                    (head.Contains("xmlns:ss=", StringComparison.OrdinalIgnoreCase) ||
                     head.Contains("<workbook", StringComparison.OrdinalIgnoreCase)))
                {
                    return "HTML";
                }
            }
        }
        catch { }
        return "OTHER";
    }

    private static bool ContainsMarkerAsciiOrUtf16(byte[] buf, int count, string marker)
    {
        var span = buf.AsSpan(0, count);
        byte[] ascii = Encoding.ASCII.GetBytes(marker);
        if (span.IndexOf(ascii) >= 0) return true;
        byte[] utf16 = Encoding.Unicode.GetBytes(marker);
        return span.IndexOf(utf16) >= 0;
    }

    private static string DecodeLeadingTextForSniff(byte[] buf, int count)
    {
        if (count >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            return Encoding.UTF8.GetString(buf, 3, Math.Min(count - 3, 1024));
        if (count >= 2 && buf[0] == 0xFF && buf[1] == 0xFE)
            return Encoding.Unicode.GetString(buf, 2, Math.Min(count - 2, 2048));
        return Encoding.UTF8.GetString(buf, 0, Math.Min(count, 1024));
    }

    public static List<ExcelSheetPreview> ParseExcel(string path, int maxSheets = 8, int maxRows = 120, int maxCols = 24)
        => ParseExcelWorkbook(path, maxSheets, maxRows, maxCols).Sheets;

    public static ExcelWorkbookPreview ParseExcelWorkbook(string path, int maxSheets = 8, int maxRows = 120, int maxCols = 24)
    {
        var sheets = new List<ExcelSheetPreview>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var sharedStrings = ReadSharedStrings(zip);
        var xfFormats = ReadExcelCellXfFormats(zip);
        var (targets, activeVisibleIndex) = ResolveWorkbookSheetTargets(zip, maxSheets);

        foreach (var (sheetName, entryPath) in targets)
        {
            var entry = zip.GetEntry(entryPath);
            if (entry == null) continue;

            using var stream = entry.Open();
            var rowsData = new List<Dictionary<int, string>>();
            int maxColIndex = -1;
            bool truncated = false;

            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });
            bool advance = reader.Read();
            while (advance)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "row")
                {
                    if (rowsData.Count >= maxRows)
                    {
                        truncated = true;
                        break;
                    }

                    var rowEl = XNode.ReadFrom(reader) as XElement;
                    advance = !reader.EOF;
                    if (rowEl == null) continue;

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

                        string val = ExtractCellValue(cEl, sharedStrings, xfFormats);
                        if (!string.IsNullOrEmpty(val))
                        {
                            rowDict[colIdx] = val;
                            if (colIdx > maxColIndex) maxColIndex = colIdx;
                        }
                    }
                    rowsData.Add(rowDict);
                    continue;
                }
                advance = reader.Read();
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

        int safeActive = sheets.Count == 0 ? 0 : Math.Clamp(activeVisibleIndex, 0, sheets.Count - 1);
        return new ExcelWorkbookPreview(sheets, safeActive);
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry == null) return list;

        try
        {
            using var stream = ssEntry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = false });
            bool advance = reader.Read();
            while (advance)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si")
                {
                    var si = XNode.ReadFrom(reader) as XElement;
                    advance = !reader.EOF;
                    if (si == null) continue;
                    var sb = new StringBuilder();
                    foreach (var t in si.Descendants(NsSpreadsheet + "t"))
                    {
                        sb.Append(t.Value);
                    }
                    list.Add(sb.ToString());
                    continue;
                }
                advance = reader.Read();
            }
        }
        catch { }
        return list;
    }

    private static Dictionary<int, (int NumFmtId, string FormatCode)> ReadExcelCellXfFormats(ZipArchive zip)
    {
        var result = new Dictionary<int, (int, string)>();
        var stylesEntry = zip.GetEntry("xl/styles.xml");
        if (stylesEntry == null) return result;

        try
        {
            using var stream = stylesEntry.Open();
            var doc = XDocument.Load(stream);

            var customFmts = new Dictionary<int, string>();
            foreach (var nf in doc.Descendants(NsSpreadsheet + "numFmt"))
            {
                if (int.TryParse((string?)nf.Attribute("numFmtId"), out int id))
                {
                    customFmts[id] = (string?)nf.Attribute("formatCode") ?? string.Empty;
                }
            }

            var cellXfs = doc.Descendants(NsSpreadsheet + "cellXfs").FirstOrDefault();
            if (cellXfs != null)
            {
                int idx = 0;
                foreach (var xf in cellXfs.Elements(NsSpreadsheet + "xf"))
                {
                    if (int.TryParse((string?)xf.Attribute("numFmtId"), out int fmtId))
                    {
                        customFmts.TryGetValue(fmtId, out var code);
                        result[idx] = (fmtId, code ?? string.Empty);
                    }
                    idx++;
                }
            }
        }
        catch { }

        return result;
    }

    private static (List<(string Name, string EntryPath)> Targets, int ActiveVisibleIndex) ResolveWorkbookSheetTargets(ZipArchive zip, int maxSheets)
    {
        var result = new List<(string, string)>();
        int activeVisibleIndex = 0;

        var wbEntry = zip.GetEntry("xl/workbook.xml");
        var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (wbEntry == null || relsEntry == null)
        {
            foreach (var e in zip.Entries.Where(x => Regex.IsMatch(x.FullName, @"^xl/worksheets/sheet\d+\.xml$", RegexOptions.IgnoreCase)).Take(maxSheets))
            {
                result.Add((Path.GetFileNameWithoutExtension(e.FullName), e.FullName));
            }
            return (result, 0);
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
            int rawActiveTab = 0;
            var wbView = wDoc.Descendants(NsSpreadsheet + "workbookView").FirstOrDefault();
            if (wbView != null && int.TryParse((string?)wbView.Attribute("activeTab"), out int parsedActive) && parsedActive >= 0)
            {
                rawActiveTab = parsedActive;
            }

            var allSheets = wDoc.Descendants(NsSpreadsheet + "sheet").ToList();
            var visibleAll = new List<(int RawIdx, string Name, string Target)>();
            for (int i = 0; i < allSheets.Count; i++)
            {
                var sEl = allSheets[i];
                string state = ((string?)sEl.Attribute("state") ?? "visible").ToLowerInvariant();
                if (state is "hidden" or "veryhidden") continue;

                string name = (string?)sEl.Attribute("name") ?? $"Sheet{i + 1}";
                string? rId = (string?)sEl.Attribute(NsRel + "id");
                if (!string.IsNullOrEmpty(rId) && relMap.TryGetValue(rId, out var target))
                {
                    visibleAll.Add((i, name, target));
                }
            }

            // Fallback if every sheet happened to be marked hidden
            if (visibleAll.Count == 0)
            {
                for (int i = 0; i < allSheets.Count; i++)
                {
                    var sEl = allSheets[i];
                    string name = (string?)sEl.Attribute("name") ?? $"Sheet{i + 1}";
                    string? rId = (string?)sEl.Attribute(NsRel + "id");
                    if (!string.IsNullOrEmpty(rId) && relMap.TryGetValue(rId, out var target))
                    {
                        visibleAll.Add((i, name, target));
                    }
                }
            }

            int desiredVisIdx = visibleAll.FindIndex(v => v.RawIdx == rawActiveTab);
            if (desiredVisIdx < 0) desiredVisIdx = 0;

            // Ensure the user's saved activeTab is included even if it sits beyond maxSheets
            if (visibleAll.Count <= maxSheets)
            {
                result.AddRange(visibleAll.Select(v => (v.Name, v.Target)));
                activeVisibleIndex = desiredVisIdx;
            }
            else if (desiredVisIdx < maxSheets)
            {
                result.AddRange(visibleAll.Take(maxSheets).Select(v => (v.Name, v.Target)));
                activeVisibleIndex = desiredVisIdx;
            }
            else
            {
                result.AddRange(visibleAll.Take(maxSheets - 1).Select(v => (v.Name, v.Target)));
                var activeItem = visibleAll[desiredVisIdx];
                result.Add((activeItem.Name, activeItem.Target));
                activeVisibleIndex = result.Count - 1;
            }
        }
        return (result, activeVisibleIndex);
    }

    private static string ExtractCellValue(
        XElement cell,
        List<string> sharedStrings,
        Dictionary<int, (int NumFmtId, string FormatCode)> xfFormats)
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

        if ((type.Length == 0 || type == "n") &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            if (int.TryParse((string?)cell.Attribute("s"), out int styleIdx) &&
                xfFormats.TryGetValue(styleIdx, out var fmt))
            {
                if (IsDateNumberFormat(fmt.NumFmtId, fmt.FormatCode) && d is >= 1 and <= 2958465)
                {
                    try
                    {
                        var dt = DateTime.FromOADate(d);
                        double frac = Math.Abs(d - Math.Truncate(d));
                        return frac > 0.0005 ? dt.ToString("yyyy-MM-dd HH:mm") : dt.ToString("yyyy-MM-dd");
                    }
                    catch { }
                }

                if (IsPercentNumberFormat(fmt.NumFmtId, fmt.FormatCode))
                {
                    return (d * 100.0).ToString("0.##", CultureInfo.InvariantCulture) + "%";
                }

                if (IsThousandsNumberFormat(fmt.NumFmtId, fmt.FormatCode))
                {
                    return d.ToString("#,##0.##", CultureInfo.InvariantCulture);
                }
            }

            // Tidy floating-point display noise like 123.450000000001
            return Math.Abs(d - Math.Round(d)) < 1e-10
                ? Math.Round(d).ToString("0", CultureInfo.InvariantCulture)
                : d.ToString("0.####", CultureInfo.InvariantCulture);
        }

        return raw;
    }

    private static bool IsDateNumberFormat(int fmtId, string code)
    {
        if (BuiltInDateFmtIds.Contains(fmtId)) return true;
        if (string.IsNullOrWhiteSpace(code)) return false;
        // Strip quoted literals and bracketed modifiers like [Red], [$-409]
        string cleaned = Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "");
        cleaned = cleaned.ToLowerInvariant();
        if (cleaned.Contains('%') || cleaned.Contains('0')) return false;
        return cleaned.Contains('y') || cleaned.Contains('d') || (cleaned.Contains('m') && cleaned.Contains('h'));
    }

    private static bool IsPercentNumberFormat(int fmtId, string code)
        => fmtId is 9 or 10 || (!string.IsNullOrEmpty(code) && code.Contains('%'));

    private static bool IsThousandsNumberFormat(int fmtId, string code)
        => fmtId is 3 or 4 or 37 or 38 or 39 or 40 || (!string.IsNullOrEmpty(code) && code.Contains("#,##0"));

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
    /// Parses a .docx / OpenXML .wps file into a styled WPF FlowDocument preserving red-header colors,
    /// run bold/italic/size, paragraph alignment, embedded images, and real bordered tables with shading.
    /// </summary>
    public static FlowDocument BuildWordFlowDocument(string path, bool darkTheme, int maxBlocks = 260)
    {
        var model = ParseWordPreviewModel(path, maxBlocks);
        return RenderWordPreviewModelToFlowDocument(model, darkTheme);
    }

    /// <summary>
    /// Thread-safe streaming Word parser (runs on background thread so 90MB+ .docx files never freeze WPF UI).
    /// </summary>
    public static WordPreviewModel ParseWordPreviewModel(string path, int maxBlocks = 260)
    {
        var blocks = new List<WordBlockModel>();
        bool truncated = false;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null)
        {
            return new WordPreviewModel(blocks, false, "未找到 Word 正文内容（word/document.xml）");
        }

        var relMap = ReadWordRelationships(zip);
        int embeddedImagesAdded = 0;

        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });

        bool enteredBody = false;
        int bodyDepth = -1;
        bool advance = reader.Read();
        while (advance)
        {
            if (!enteredBody)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "body")
                {
                    enteredBody = true;
                    bodyDepth = reader.Depth;
                }
                advance = reader.Read();
                continue;
            }
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == bodyDepth && reader.LocalName == "body")
            {
                break;
            }
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != bodyDepth + 1 || reader.LocalName is not ("p" or "tbl"))
            {
                advance = reader.Read();
                continue;
            }
            if (blocks.Count >= maxBlocks)
            {
                truncated = true;
                break;
            }

            var el = XNode.ReadFrom(reader) as XElement;
            advance = !reader.EOF;
            if (el == null) continue;

            if (el.Name == NsWord + "p")
            {
                var images = new List<BitmapImage>();
                if (embeddedImagesAdded < 16)
                {
                    var rIds = el.Descendants()
                        .Select(d => d.Name.LocalName switch
                        {
                            "blip" => (string?)d.Attribute(NsRel + "embed"),
                            "imagedata" => (string?)d.Attribute(NsRel + "id"),
                            _ => null
                        })
                        .Where(id => !string.IsNullOrEmpty(id))
                        .Distinct()
                        .ToList();

                    foreach (var rId in rIds)
                    {
                        if (embeddedImagesAdded >= 16) break;
                        if (rId != null && relMap.TryGetValue(rId, out var imgPath))
                        {
                            var bmp = TryLoadZipImage(zip, imgPath, decodeWidth: 900, maxBytes: 3 * 1024 * 1024);
                            if (bmp != null)
                            {
                                images.Add(bmp);
                                embeddedImagesAdded++;
                            }
                        }
                    }
                }

                string rawPlain = string.Concat(el.Descendants(NsWord + "t").Select(t => t.Value)).TrimEnd();
                if (string.IsNullOrWhiteSpace(rawPlain) && images.Count == 0) continue;

                var pPr = el.Element(NsWord + "pPr");
                string? styleVal = (string?)pPr?.Element(NsWord + "pStyle")?.Attribute(NsWord + "val");
                string? jcVal = ((string?)pPr?.Element(NsWord + "jc")?.Attribute(NsWord + "val"))?.ToLowerInvariant();
                bool isHeadingStyle = !string.IsNullOrEmpty(styleVal) &&
                    (styleVal.Contains("Heading", StringComparison.OrdinalIgnoreCase)
                     || styleVal.Contains("Title", StringComparison.OrdinalIgnoreCase)
                     || styleVal.Contains("标题", StringComparison.OrdinalIgnoreCase));

                var alignment = jcVal switch
                {
                    "center" => TextAlignment.Center,
                    "right" or "end" => TextAlignment.Right,
                    "both" or "distribute" => TextAlignment.Justify,
                    _ => TextAlignment.Left
                };

                var runs = new List<WordRunModel>();
                if (!string.IsNullOrWhiteSpace(rawPlain))
                {
                    foreach (var child in el.Descendants(NsWord + "r"))
                    {
                        string runText = string.Concat(child.Elements(NsWord + "t").Select(t => t.Value));
                        bool hasBreak = child.Elements(NsWord + "br").Any();
                        if (runText.Length == 0 && !hasBreak) continue;

                        var rPr = child.Element(NsWord + "rPr");
                        bool isBold = isHeadingStyle || (rPr?.Element(NsWord + "b") != null &&
                            !string.Equals((string?)rPr.Element(NsWord + "b")?.Attribute(NsWord + "val"), "0", StringComparison.Ordinal));
                        bool isItalic = rPr?.Element(NsWord + "i") != null &&
                            !string.Equals((string?)rPr.Element(NsWord + "i")?.Attribute(NsWord + "val"), "0", StringComparison.Ordinal);
                        double fontSize = isHeadingStyle ? 15.0 : 12.6;
                        if (int.TryParse((string?)rPr?.Element(NsWord + "sz")?.Attribute(NsWord + "val"), out int halfPts) && halfPts > 0)
                        {
                            fontSize = Math.Clamp(halfPts / 2.0, 11.0, 22.0);
                        }
                        string? hexColor = (string?)rPr?.Element(NsWord + "color")?.Attribute(NsWord + "val");
                        runs.Add(new WordRunModel(runText, isBold, isItalic, fontSize, hexColor, hasBreak));
                    }
                }

                blocks.Add(new WordBlockModel(new WordParagraphModel(alignment, isHeadingStyle, runs, images, rawPlain), null));
            }
            else if (el.Name == NsWord + "tbl")
            {
                var tblModel = ParseWordTableModel(el);
                if (tblModel != null) blocks.Add(new WordBlockModel(null, tblModel));
            }
        }

        return new WordPreviewModel(
            blocks,
            truncated,
            blocks.Count == 0 ? "（文档为空或仅包含矢量图形，可点右上角「📄 原版排版」查看）" : null);
    }

    private static WordTableModel? ParseWordTableModel(XElement tblEl)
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

        var rows = new List<List<WordTableCellModel>>(trList.Count);
        foreach (var tr in trList)
        {
            var rowCells = new List<WordTableCellModel>();
            int colUsed = 0;
            foreach (var tc in tr.Elements(NsWord + "tc"))
            {
                if (colUsed >= maxCols) break;
                var tcPr = tc.Element(NsWord + "tcPr");
                int span = 1;
                string? gs = (string?)tcPr?.Element(NsWord + "gridSpan")?.Attribute(NsWord + "val");
                if (int.TryParse(gs, out int parsedSpan) && parsedSpan > 1) span = Math.Min(parsedSpan, maxCols - colUsed);

                var paraTexts = tc.Elements(NsWord + "p")
                    .Select(p => string.Concat(p.Descendants(NsWord + "t").Select(t => t.Value)).Trim())
                    .Where(s => s.Length > 0);
                string cellText = string.Join("\n", paraTexts);
                string? fillHex = (string?)tcPr?.Element(NsWord + "shd")?.Attribute(NsWord + "fill");
                rowCells.Add(new WordTableCellModel(cellText, span, fillHex));
                colUsed += span;
            }
            rows.Add(rowCells);
        }
        return new WordTableModel(maxCols, rows);
    }

    public static FlowDocument RenderWordPreviewModelToFlowDocument(WordPreviewModel model, bool darkTheme)
    {
        var doc = new FlowDocument
        {
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 13.0,
            PagePadding = new Thickness(20, 14, 20, 20),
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

        if (!string.IsNullOrEmpty(model.EmptyMessage) && model.Blocks.Count == 0)
        {
            doc.Blocks.Add(new Paragraph(new Run(model.EmptyMessage)) { Foreground = mutedBrush });
            return doc;
        }

        foreach (var block in model.Blocks)
        {
            if (block.Paragraph != null)
            {
                var pm = block.Paragraph;
                foreach (var bmp in pm.Images)
                {
                    var imgControl = new System.Windows.Controls.Image
                    {
                        Source = bmp,
                        MaxHeight = 420,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        Margin = new Thickness(0, 6, 0, 8)
                    };
                    RenderOptions.SetBitmapScalingMode(imgControl, BitmapScalingMode.HighQuality);
                    doc.Blocks.Add(new BlockUIContainer(imgControl));
                }

                if (string.IsNullOrWhiteSpace(pm.FallbackText)) continue;

                var p = new Paragraph
                {
                    Margin = pm.IsHeading ? new Thickness(0, 10, 0, 4) : new Thickness(0, 1.5, 0, 3),
                    TextAlignment = pm.Alignment
                };
                bool addedAny = false;
                foreach (var rm in pm.Runs)
                {
                    System.Windows.Media.Brush fg = pm.IsHeading ? headingBrush : textBrush;
                    if (!string.IsNullOrWhiteSpace(rm.ColorHex) && TryResolveVividRunBrush(rm.ColorHex, darkTheme, out var customBrush))
                    {
                        fg = customBrush;
                    }
                    if (rm.Text.Length > 0)
                    {
                        p.Inlines.Add(new Run(rm.Text)
                        {
                            FontWeight = rm.Bold ? FontWeights.Bold : FontWeights.Normal,
                            FontStyle = rm.Italic ? FontStyles.Italic : FontStyles.Normal,
                            FontSize = rm.FontSize,
                            Foreground = fg
                        });
                        addedAny = true;
                    }
                    if (rm.LineBreak)
                    {
                        p.Inlines.Add(new LineBreak());
                        addedAny = true;
                    }
                }
                if (!addedAny)
                {
                    p.Inlines.Add(new Run(pm.FallbackText) { FontSize = pm.IsHeading ? 14.5 : 12.6, Foreground = pm.IsHeading ? headingBrush : textBrush });
                }
                doc.Blocks.Add(p);
            }
            else if (block.Table != null)
            {
                var tm = block.Table;
                var table = new Table
                {
                    CellSpacing = 0,
                    Margin = new Thickness(0, 6, 0, 10),
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(0.75)
                };
                for (int c = 0; c < tm.MaxCols; c++) table.Columns.Add(new TableColumn());
                var rg = new TableRowGroup();
                for (int r = 0; r < tm.Rows.Count; r++)
                {
                    var row = new TableRow
                    {
                        Background = r == 0 ? headerBgBrush : (r % 2 == 1 ? altRowBgBrush : System.Windows.Media.Brushes.Transparent)
                    };
                    foreach (var cm in tm.Rows[r])
                    {
                        System.Windows.Media.Brush? cellBg = null;
                        if (!string.IsNullOrWhiteSpace(cm.FillHex) &&
                            !string.Equals(cm.FillHex, "auto", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(cm.FillHex, "FFFFFF", StringComparison.OrdinalIgnoreCase) &&
                            cm.FillHex.Length == 6)
                        {
                            try
                            {
                                var fc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#" + cm.FillHex);
                                var sb = new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(darkTheme ? 0x38 : 0x55), fc.R, fc.G, fc.B));
                                sb.Freeze();
                                cellBg = sb;
                            }
                            catch { }
                        }
                        var cell = new TableCell(new Paragraph(new Run(cm.Text))
                        {
                            Margin = new Thickness(0),
                            FontSize = 11.4,
                            LineHeight = 16.5,
                            FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = textBrush
                        })
                        {
                            ColumnSpan = cm.ColumnSpan,
                            BorderBrush = borderBrush,
                            BorderThickness = new Thickness(0.5),
                            Padding = new Thickness(6, 4, 6, 4)
                        };
                        if (cellBg != null) cell.Background = cellBg;
                        row.Cells.Add(cell);
                    }
                    rg.Rows.Add(row);
                }
                table.RowGroups.Add(rg);
                doc.Blocks.Add(table);
            }
        }

        if (model.Truncated)
        {
            doc.Blocks.Add(new Paragraph(new Run("... 文档内容较长，仅快速渲染前部章节。点右上角「📄 原版排版」或按 Enter 查看完整文档。"))
            {
                Foreground = mutedBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 12, 0, 0)
            });
        }

        return doc;
    }

    private static Dictionary<string, string> ReadWordRelationships(ZipArchive zip)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var relEntry = zip.GetEntry("word/_rels/document.xml.rels");
        if (relEntry == null) return map;

        try
        {
            using var rs = relEntry.Open();
            var doc = XDocument.Load(rs);
            foreach (var rel in doc.Descendants().Where(x => x.Name.LocalName == "Relationship"))
            {
                string? id = (string?)rel.Attribute("Id");
                string? target = (string?)rel.Attribute("Target");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(target)) continue;
                string normalized = target.TrimStart('/').Replace('\\', '/');
                if (!normalized.StartsWith("word/", StringComparison.OrdinalIgnoreCase))
                    normalized = "word/" + normalized;
                map[id] = normalized;
            }
        }
        catch { }
        return map;
    }

    private static BitmapImage? TryLoadZipImage(ZipArchive zip, string entryPath, int decodeWidth, long maxBytes)
    {
        try
        {
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, entryPath, StringComparison.OrdinalIgnoreCase));
            if (entry == null || entry.Length <= 0 || entry.Length > maxBytes) return null;

            using var es = entry.Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static bool TryResolveVividRunBrush(string hex, bool darkTheme, out System.Windows.Media.Brush brush)
    {
        brush = System.Windows.Media.Brushes.Transparent;
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6 || string.Equals(clean, "auto", StringComparison.OrdinalIgnoreCase)) return false;

        try
        {
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#" + clean);
            double luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            // In dark theme, keep vivid colors (red headers, blue links, gold) and skip near-black ink so text stays readable
            if (darkTheme && luma < 0.22 && Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) < 50)
                return false;
            // In light theme, skip pure white ink on light backgrounds
            if (!darkTheme && luma > 0.90)
                return false;

            var sb = new SolidColorBrush(c);
            sb.Freeze();
            brush = sb;
            return true;
        }
        catch { return false; }
    }

    private static Table? BuildWordTable(
        XElement tblEl,
        System.Windows.Media.Brush textBrush,
        System.Windows.Media.Brush borderBrush,
        System.Windows.Media.Brush headerBgBrush,
        System.Windows.Media.Brush altRowBgBrush,
        bool darkTheme)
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
                var tcPr = tc.Element(NsWord + "tcPr");
                int span = 1;
                string? gs = (string?)tcPr?.Element(NsWord + "gridSpan")?.Attribute(NsWord + "val");
                if (int.TryParse(gs, out int parsedSpan) && parsedSpan > 1) span = Math.Min(parsedSpan, maxCols - colUsed);

                var paraTexts = tc.Elements(NsWord + "p")
                    .Select(p => string.Concat(p.Descendants(NsWord + "t").Select(t => t.Value)).Trim())
                    .Where(s => s.Length > 0);
                string cellText = string.Join("\n", paraTexts);

                System.Windows.Media.Brush? cellBg = null;
                string? fillHex = (string?)tcPr?.Element(NsWord + "shd")?.Attribute(NsWord + "fill");
                if (!string.IsNullOrWhiteSpace(fillHex) &&
                    !string.Equals(fillHex, "auto", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(fillHex, "FFFFFF", StringComparison.OrdinalIgnoreCase) &&
                    fillHex.Length == 6)
                {
                    try
                    {
                        var fc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#" + fillHex);
                        var sb = new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(darkTheme ? 0x38 : 0x55), fc.R, fc.G, fc.B));
                        sb.Freeze();
                        cellBg = sb;
                    }
                    catch { }
                }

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
                if (cellBg != null) cell.Background = cellBg;
                row.Cells.Add(cell);
                colUsed += span;
            }
            rg.Rows.Add(row);
        }
        table.RowGroups.Add(rg);
        return table;
    }

    public static BitmapImage? TryExtractAppleIWorkPreviewImage(string path)
    {
        string[] candidateNames =
        {
            "preview.jpg",
            "preview-web.jpg",
            "QuickLook/Preview.jpg",
            "QuickLook/Thumbnail.jpg",
            "preview.png"
        };

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            foreach (var name in candidateNames)
            {
                var bmp = TryLoadZipImage(zip, name, decodeWidth: 1600, maxBytes: 12 * 1024 * 1024);
                if (bmp != null) return bmp;
            }
        }
        catch { }
        return null;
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

    /// <summary>
    /// Thread-safe zero-install PowerPoint preview model extracting cover thumbnail, text lines,
    /// and embedded slide raster images so image-heavy training decks render cleanly without Office.
    /// </summary>
    public static PptPreviewModel ParsePowerPointPreviewModel(string path, int maxSlides = 30, int maxImages = 18)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        BitmapImage? cover = TryLoadZipImage(zip, "docProps/thumbnail.jpeg", 960, 4 * 1024 * 1024)
            ?? TryLoadZipImage(zip, "docProps/thumbnail.jpg", 960, 4 * 1024 * 1024)
            ?? TryLoadZipImage(zip, "docProps/thumbnail.png", 960, 4 * 1024 * 1024);

        var allSlides = zip.Entries
            .Select(e =>
            {
                var m = Regex.Match(e.FullName, @"^ppt/slides/slide(\d+)\.xml$", RegexOptions.IgnoreCase);
                return m.Success ? (Entry: e, Num: int.Parse(m.Groups[1].Value)) : (Entry: null!, Num: -1);
            })
            .Where(x => x.Num > 0)
            .OrderBy(x => x.Num)
            .ToList();

        if (allSlides.Count == 0 && cover == null)
        {
            return new PptPreviewModel(null, new List<PptSlideModel>(), 0, 0, "未检测到幻灯片内容");
        }

        int imagesCount = cover != null ? 1 : 0;
        var slides = new List<PptSlideModel>();
        var allowedImgExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

        foreach (var (entry, num) in allSlides.Take(maxSlides))
        {
            var lines = new List<string>();
            var slideImages = new List<BitmapImage>();

            using (var stream = entry.Open())
            {
                var doc = XDocument.Load(stream);
                foreach (var p in doc.Descendants(NsDrawing + "p"))
                {
                    string line = string.Concat(p.Descendants(NsDrawing + "t").Select(t => t.Value)).Trim();
                    if (!string.IsNullOrEmpty(line)) lines.Add(line);
                }

                if (imagesCount < maxImages)
                {
                    var relEntry = zip.GetEntry($"ppt/slides/_rels/slide{num}.xml.rels");
                    if (relEntry != null)
                    {
                        var relMap = new Dictionary<string, string>(StringComparer.Ordinal);
                        try
                        {
                            using var rs = relEntry.Open();
                            var rDoc = XDocument.Load(rs);
                            foreach (var rel in rDoc.Descendants().Where(x => x.Name.LocalName == "Relationship"))
                            {
                                string? id = (string?)rel.Attribute("Id");
                                string? target = (string?)rel.Attribute("Target");
                                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(target)) continue;
                                string norm = target.Replace('\\', '/');
                                if (norm.StartsWith("../", StringComparison.Ordinal)) norm = "ppt/" + norm[3..];
                                else if (!norm.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase)) norm = "ppt/slides/" + norm.TrimStart('/');
                                relMap[id] = norm;
                            }
                        }
                        catch { }

                        var rIds = doc.Descendants()
                            .Where(d => d.Name.LocalName == "blip")
                            .Select(d => (string?)d.Attribute(NsRel + "embed"))
                            .Where(id => !string.IsNullOrEmpty(id))
                            .Distinct()
                            .ToList();

                        foreach (var rId in rIds)
                        {
                            if (imagesCount >= maxImages) break;
                            if (rId != null && relMap.TryGetValue(rId, out var imgPath) &&
                                allowedImgExts.Contains(Path.GetExtension(imgPath)))
                            {
                                var bmp = TryLoadZipImage(zip, imgPath, decodeWidth: 900, maxBytes: 4 * 1024 * 1024);
                                if (bmp != null)
                                {
                                    slideImages.Add(bmp);
                                    imagesCount++;
                                }
                            }
                        }
                    }
                }
            }

            slides.Add(new PptSlideModel(num, lines, slideImages));
        }

        return new PptPreviewModel(cover, slides, allSlides.Count, imagesCount);
    }

    public static FlowDocument RenderPowerPointFlowDocument(PptPreviewModel model, bool darkTheme)
    {
        var doc = new FlowDocument
        {
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 13.0,
            PagePadding = new Thickness(20, 14, 20, 20),
            LineHeight = 22.0,
            ColumnWidth = double.PositiveInfinity
        };

        var textBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromRgb(0xEC, 0xF0, 0xF5) : System.Windows.Media.Color.FromRgb(0x1E, 0x29, 0x3B));
        var headingBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromRgb(0xF5, 0xC4, 0x51) : System.Windows.Media.Color.FromRgb(0x02, 0x84, 0xC7));
        var mutedBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8) : System.Windows.Media.Color.FromRgb(0x64, 0x74, 0x8B));
        var dividerBrush = new SolidColorBrush(darkTheme ? System.Windows.Media.Color.FromArgb(0x40, 0x94, 0xA3, 0xB8) : System.Windows.Media.Color.FromArgb(0x40, 0x64, 0x74, 0x8B));
        textBrush.Freeze(); headingBrush.Freeze(); mutedBrush.Freeze(); dividerBrush.Freeze();
        doc.Foreground = textBrush;

        if (!string.IsNullOrEmpty(model.EmptyMessage) && model.Slides.Count == 0 && model.CoverThumbnail == null)
        {
            doc.Blocks.Add(new Paragraph(new Run(model.EmptyMessage)) { Foreground = mutedBrush });
            return doc;
        }

        if (model.CoverThumbnail != null)
        {
            doc.Blocks.Add(new Paragraph(new Run($"幻灯片封面（共 {model.TotalSlides} 页）"))
            {
                Foreground = headingBrush,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14.0,
                Margin = new Thickness(0, 2, 0, 6)
            });
            var coverImg = new System.Windows.Controls.Image
            {
                Source = model.CoverThumbnail,
                MaxHeight = 360,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14)
            };
            RenderOptions.SetBitmapScalingMode(coverImg, BitmapScalingMode.HighQuality);
            doc.Blocks.Add(new BlockUIContainer(coverImg));
        }

        foreach (var s in model.Slides)
        {
            doc.Blocks.Add(new Paragraph(new Run($"── 第 {s.Number} 页 ──"))
            {
                Foreground = headingBrush,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Margin = new Thickness(0, 12, 0, 4),
                BorderBrush = dividerBrush,
                BorderThickness = new Thickness(0, 0, 0, 0.75),
                Padding = new Thickness(0, 0, 0, 2)
            });

            foreach (var bmp in s.Images)
            {
                var img = new System.Windows.Controls.Image
                {
                    Source = bmp,
                    MaxHeight = 360,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 6)
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                doc.Blocks.Add(new BlockUIContainer(img));
            }

            if (s.Lines.Count == 0 && s.Images.Count == 0)
            {
                doc.Blocks.Add(new Paragraph(new Run("（本页无可读文字或仅含矢量形状）")) { Foreground = mutedBrush, FontSize = 11.5 });
            }
            else
            {
                foreach (var line in s.Lines)
                {
                    doc.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0, 1.5, 0, 2.5), FontSize = 12.6 });
                }
            }
        }

        if (model.TotalSlides > model.Slides.Count)
        {
            doc.Blocks.Add(new Paragraph(new Run($"... 其余 {model.TotalSlides - model.Slides.Count} 页已省略，点右上角「📄 原版排版」或按 Enter 查看完整演示文稿。"))
            {
                Foreground = mutedBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 12, 0, 0)
            });
        }
        return doc;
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

    public static string ParseArchiveGeneric(string path, int maxEntries = 250)
    {
        string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
        if (ext == ".zip") return ParseZipArchive(path, maxEntries);

        // 1. .NET 10 built-in TarReader for .tar / .tgz / .tar.gz
        if (ext is ".tar" or ".tgz" || path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using Stream stream = ext == ".tar" ? fs : new GZipStream(fs, CompressionMode.Decompress);
                using var reader = new TarReader(stream);

                var lines = new List<string>();
                int count = 0;
                long totalBytes = 0;
                while (reader.GetNextEntry() is { } entry)
                {
                    count++;
                    bool isDir = entry.EntryType == TarEntryType.Directory;
                    if (!isDir) totalBytes += Math.Max(0, entry.Length);
                    if (lines.Count < maxEntries)
                    {
                        string tag = isDir ? "[目录]" : $"{FileEntry.FormatFileSize(entry.Length),9}";
                        lines.Add($"{tag}  {entry.ModificationTime:yyyy-MM-dd HH:mm}  {entry.Name}");
                    }
                }

                var sb = new StringBuilder();
                sb.AppendLine($"归档包共 {count} 项  ·  解压总大小约 {FileEntry.FormatFileSize(totalBytes)}");
                sb.AppendLine(new string('─', 64));
                foreach (var l in lines) sb.AppendLine(l);
                if (count > maxEntries) sb.AppendLine($"\n... 其余 {count - maxEntries} 项已省略");
                return sb.ToString();
            }
            catch { }
        }

        // 2. Windows 11 built-in bsdtar (supports .7z, .rar, .iso, .cab, .bz2, .xz, .zst)
        string sysTar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (File.Exists(sysTar))
        {
            var (ok, output) = RunExternalArchiveList(sysTar, $"-tvf \"{path}\"", timeoutMs: 4500);
            if (ok && !string.IsNullOrWhiteSpace(output))
            {
                return FormatExternalListing("压缩包内容清单", output, maxEntries);
            }
        }

        // 3. Optional local 7-Zip / WinRAR fallback (for encrypted or legacy RAR5 on older Win10)
        string sevenZip = @"C:\Program Files\7-Zip\7z.exe";
        if (File.Exists(sevenZip))
        {
            var (ok, output) = RunExternalArchiveList(sevenZip, $"l \"{path}\"", timeoutMs: 4500);
            if (ok && !string.IsNullOrWhiteSpace(output))
                return FormatExternalListing("7-Zip 目录", output, maxEntries);
        }

        string unrar = @"C:\Program Files\WinRAR\UnRAR.exe";
        if (File.Exists(unrar))
        {
            var (ok, output) = RunExternalArchiveList(unrar, $"lb \"{path}\"", timeoutMs: 4500);
            if (ok && !string.IsNullOrWhiteSpace(output))
                return FormatExternalListing("WinRAR 目录", output, maxEntries);
        }

        throw new NotSupportedException("无法读取此压缩包目录（可能已加密、格式损坏或系统版本较老）");
    }

    private static (bool Ok, string Output) RunExternalArchiveList(string exe, string args, int timeoutMs)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                }
            };
            p.Start();
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                return (false, string.Empty);
            }
            string stdout = outTask.GetAwaiter().GetResult();
            return (p.ExitCode == 0, stdout);
        }
        catch { return (false, string.Empty); }
    }

    private static string FormatExternalListing(string label, string rawOutput, int maxEntries)
    {
        var lines = rawOutput
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd())
            .Where(l => l.Length > 0)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"{label}（共 {lines.Count} 行）");
        sb.AppendLine(new string('─', 64));
        foreach (var l in lines.Take(maxEntries)) sb.AppendLine(l);
        if (lines.Count > maxEntries) sb.AppendLine($"\n... 其余 {lines.Count - maxEntries} 行已省略");
        return sb.ToString();
    }

    /// <summary>
    /// Safely extracts readable UTF-16LE Chinese/text paragraphs from proprietary binary OLE2 files
    /// (.wps / .et / .dps / .doc / .xls / .ppt) when no native previewer is available.
    /// </summary>
    public static string ExtractLegacyBinaryPreviewText(string path, int maxChars = 12000)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int toRead = (int)Math.Min(fs.Length, 512 * 1024);
        var buf = new byte[toRead];
        int read = fs.Read(buf, 0, toRead);
        if (read < 16) return string.Empty;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder();

        void CollectFromOffset(int startByte)
        {
            var cur = new StringBuilder();
            void FlushRun()
            {
                if (cur.Length >= 4)
                {
                    string s = cur.ToString().Trim();
                    int cjkCount = s.Count(ch => ch is >= '\u4E00' and <= '\u9FFF');
                    bool hasReadableSentence = cjkCount >= 2 || (s.Length >= 10 && s.All(ch => ch < 128 && (char.IsLetterOrDigit(ch) || char.IsPunctuation(ch) || ch == ' ')));
                    if (hasReadableSentence && !IsOleNoise(s) && seen.Add(s))
                    {
                        sb.AppendLine(s);
                    }
                }
                cur.Clear();
            }

            for (int i = startByte; i + 1 < read && sb.Length < maxChars; i += 2)
            {
                char ch = (char)(buf[i] | (buf[i + 1] << 8));
                bool printable = ch is >= '\u4E00' and <= '\u9FFF'
                                 || ch is >= '\u3000' and <= '\u303F'
                                 || ch is >= '\uFF00' and <= '\uFFEF'
                                 || ch is >= ' ' and <= '~'
                                 || ch is '\t';
                if (printable)
                {
                    cur.Append(ch);
                }
                else
                {
                    FlushRun();
                }
            }
            FlushRun();
        }

        CollectFromOffset(0);
        if (sb.Length < 40) CollectFromOffset(1);

        if (sb.Length < 12) return string.Empty;

        return "【文档文字速览（兼容模式）】\n" +
               "（已自动提取文档内可读文字；按 Enter 用默认软件完整打开）\n" +
               new string('─', 64) + "\n" +
               sb.ToString();
    }

    private static bool IsOleNoise(string s)
    {
        foreach (var tok in OleNoiseTokens)
        {
            if (s.Contains(tok, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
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

    // === v3.12.0: Smart text decode + CSV/TSV table + XMind + EML + Markdown HTML ===

    private static string ReadTextSmart(string path, int maxBytes = 256 * 1024)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int toRead = (int)Math.Min(fs.Length, maxBytes);
        var buf = new byte[toRead];
        int n = fs.Read(buf, 0, toRead);
        return DecodeTextSmart(buf, n);
    }

    private static string DecodeTextSmart(byte[] buf, int count)
    {
        if (count <= 0) return string.Empty;
        if (count >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            return Encoding.UTF8.GetString(buf, 3, count - 3);
        if (count >= 2 && buf[0] == 0xFF && buf[1] == 0xFE)
            return Encoding.Unicode.GetString(buf, 2, count - 2);
        if (count >= 2 && buf[0] == 0xFE && buf[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(buf, 2, count - 2);

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buf, 0, count);
        }
        catch (DecoderFallbackException)
        {
            return TryDecodeCodePage(buf, count, 936, 0x00000008)
                ?? TryDecodeCodePage(buf, count, 54936, 0x00000008)
                ?? TryDecodeCodePage(buf, count, CP_ACP, 0)
                ?? Encoding.UTF8.GetString(buf, 0, count);
        }
    }

    private static string? TryDecodeCodePage(byte[] buf, int count, uint codePage, uint flags)
    {
        try
        {
            int charLen = MultiByteToWideChar(codePage, flags, buf, count, null, 0);
            if (charLen <= 0) return null;
            var chars = new char[charLen];
            int written = MultiByteToWideChar(codePage, flags, buf, count, chars, charLen);
            return written > 0 ? new string(chars, 0, written) : null;
        }
        catch { return null; }
    }

    public static ExcelWorkbookPreview ParseCsvAsExcelWorkbook(string path, int maxRows = 300, int maxCols = 40)
    {
        string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
        string raw = ReadTextSmart(path, 2 * 1024 * 1024);
        string firstLine = raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;

        char delim = ext == ".tsv" ? '\t' : DetectCsvDelimiter(firstLine);
        var rows = ParseRfc4180Csv(raw, delim, maxRows + 1, maxCols, out bool truncated);

        var dt = new DataTable(Path.GetFileName(path));
        if (rows.Count == 0)
        {
            dt.Columns.Add("内容", typeof(string));
            return new ExcelWorkbookPreview(new List<ExcelSheetPreview> { new("表格", dt, false) }, 0);
        }

        int colCount = Math.Clamp(rows.Max(r => r.Count), 1, maxCols);
        var headerRow = rows[0];
        var usedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < colCount; c++)
        {
            string h = c < headerRow.Count ? headerRow[c].Trim() : string.Empty;
            if (string.IsNullOrEmpty(h)) h = ColumnIndexToName(c);
            string unique = h;
            int dup = 2;
            while (!usedHeaders.Add(unique)) unique = $"{h}_{dup++}";
            dt.Columns.Add(unique, typeof(string));
        }

        for (int r = 1; r < rows.Count; r++)
        {
            var dr = dt.NewRow();
            var src = rows[r];
            for (int c = 0; c < colCount; c++)
            {
                dr[c] = c < src.Count ? src[c] : string.Empty;
            }
            dt.Rows.Add(dr);
        }

        string sheetLabel = ext == ".tsv" ? "TSV 表格" : "CSV 表格";
        return new ExcelWorkbookPreview(new List<ExcelSheetPreview> { new(sheetLabel, dt, truncated) }, 0);
    }

    private static char DetectCsvDelimiter(string line)
    {
        int commas = line.Count(c => c == ',');
        int semis = line.Count(c => c == ';');
        int tabs = line.Count(c => c == '\t');
        if (tabs > commas && tabs > semis) return '\t';
        if (semis > commas && semis > 0) return ';';
        return ',';
    }

    private static List<List<string>> ParseRfc4180Csv(string text, char delim, int maxRows, int maxCols, out bool truncated)
    {
        var rows = new List<List<string>>();
        var curRow = new List<string>();
        var curField = new StringBuilder();
        bool inQuotes = false;
        truncated = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        curField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    curField.Append(ch);
                }
                continue;
            }

            if (ch == '"' && curField.Length == 0)
            {
                inQuotes = true;
            }
            else if (ch == delim)
            {
                if (curRow.Count < maxCols) curRow.Add(curField.ToString());
                else truncated = true;
                curField.Clear();
            }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (curRow.Count < maxCols) curRow.Add(curField.ToString());
                curField.Clear();
                if (curRow.Any(s => s.Length > 0))
                {
                    rows.Add(curRow);
                    if (rows.Count >= maxRows)
                    {
                        truncated = i < text.Length - 1;
                        return rows;
                    }
                }
                curRow = new List<string>();
            }
            else
            {
                curField.Append(ch);
            }
        }

        if (curField.Length > 0 || curRow.Count > 0)
        {
            if (curRow.Count < maxCols) curRow.Add(curField.ToString());
            if (curRow.Any(s => s.Length > 0)) rows.Add(curRow);
        }
        return rows;
    }

    public static BitmapImage? TryExtractXMindPreviewImage(string path)
    {
        string[] candidates =
        {
            "Thumbnails/thumbnail.png",
            "Thumbnails/thumbnail.jpg",
            "thumbnail.png"
        };
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            foreach (var name in candidates)
            {
                var bmp = TryLoadZipImage(zip, name, decodeWidth: 1600, maxBytes: 12 * 1024 * 1024);
                if (bmp != null) return bmp;
            }
        }
        catch { }
        return null;
    }

    public static string ParseXMindOutline(string path, int maxNodes = 300)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var jsonEntry = zip.GetEntry("content.json");
        if (jsonEntry == null) return "未找到 XMind 缩略图或大纲内容。";

        using var s = jsonEntry.Open();
        using var doc = JsonDocument.Parse(s);
        var sb = new StringBuilder();
        int count = 0;

        void WalkTopic(JsonElement topic, string indent, bool isLast, bool isRoot)
        {
            if (count >= maxNodes) return;
            count++;
            string title = topic.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "（空节点）") : "（空节点）";
            if (isRoot) sb.AppendLine($"◆ {title}");
            else sb.AppendLine($"{indent}{(isLast ? "└─ " : "├─ ")}{title}");

            if (topic.TryGetProperty("children", out var chEl) &&
                chEl.TryGetProperty("attached", out var attEl) &&
                attEl.ValueKind == JsonValueKind.Array)
            {
                int len = attEl.GetArrayLength();
                string nextIndent = isRoot ? "  " : indent + (isLast ? "   " : "│  ");
                for (int i = 0; i < len && count < maxNodes; i++)
                {
                    WalkTopic(attEl[i], nextIndent, i == len - 1, isRoot: false);
                }
            }
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            int sheetIdx = 1;
            foreach (var sheet in doc.RootElement.EnumerateArray())
            {
                if (count >= maxNodes) break;
                string sheetTitle = sheet.TryGetProperty("title", out var st) ? (st.GetString() ?? $"画布 {sheetIdx}") : $"画布 {sheetIdx}";
                sb.AppendLine($"═══ {sheetTitle} ═══");
                if (sheet.TryGetProperty("rootTopic", out var rootTopic))
                {
                    WalkTopic(rootTopic, string.Empty, isLast: true, isRoot: true);
                }
                sb.AppendLine();
                sheetIdx++;
            }
        }

        if (count >= maxNodes) sb.AppendLine($"... 节点较多，已展示前 {maxNodes} 个主题");
        return sb.Length > 0 ? sb.ToString() : "（空思维导图）";
    }

    public static string ParseEmlPreview(string path)
    {
        string raw = ReadTextSmart(path, 256 * 1024);
        int sepIdx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        int sepLen = 4;
        if (sepIdx < 0)
        {
            sepIdx = raw.IndexOf("\n\n", StringComparison.Ordinal);
            sepLen = 2;
        }

        string headerText = sepIdx >= 0 ? raw[..sepIdx] : raw;
        string bodyText = sepIdx >= 0 ? raw[(sepIdx + sepLen)..] : string.Empty;

        // Unfold RFC 5322 continuation lines
        var unfolded = Regex.Replace(headerText, @"\r?\n[ \t]+", " ");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in unfolded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            string val = DecodeRfc2047(line[(colon + 1)..].Trim());
            if (!headers.ContainsKey(key)) headers[key] = val;
        }

        var sb = new StringBuilder();
        if (headers.TryGetValue("Subject", out var subj)) sb.AppendLine($"主题：{subj}");
        if (headers.TryGetValue("From", out var from)) sb.AppendLine($"发件人：{from}");
        if (headers.TryGetValue("To", out var to)) sb.AppendLine($"收件人：{to}");
        if (headers.TryGetValue("Date", out var date)) sb.AppendLine($"时间：{date}");
        sb.AppendLine(new string('─', 64));

        // If HTML-only body, strip tags cleanly for readable preview
        string cleanedBody = bodyText;
        if (cleanedBody.Contains("<html", StringComparison.OrdinalIgnoreCase) || cleanedBody.Contains("<div", StringComparison.OrdinalIgnoreCase))
        {
            cleanedBody = Regex.Replace(cleanedBody, @"<(script|style)[^>]*>.*?</\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            cleanedBody = Regex.Replace(cleanedBody, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            cleanedBody = Regex.Replace(cleanedBody, @"</(p|div|tr|li|h[1-6])>", "\n", RegexOptions.IgnoreCase);
            cleanedBody = Regex.Replace(cleanedBody, @"<[^>]+>", "");
            cleanedBody = WebUtility.HtmlDecode(cleanedBody);
            cleanedBody = Regex.Replace(cleanedBody, @"\n{3,}", "\n\n").Trim();
        }
        sb.Append(cleanedBody.Length > 20000 ? cleanedBody[..20000] + "\n\n... (正文较长，已截断)" : cleanedBody);
        return sb.ToString();
    }

    private static string DecodeRfc2047(string input)
    {
        if (!input.Contains("=?", StringComparison.Ordinal)) return input;
        return Regex.Replace(input, @"=\?([^?]+)\?([BQ])\?([^?]+)\?=", m =>
        {
            string charset = m.Groups[1].Value;
            string encType = m.Groups[2].Value.ToUpperInvariant();
            string payload = m.Groups[3].Value;
            try
            {
                byte[] bytes;
                if (encType == "B")
                {
                    bytes = Convert.FromBase64String(payload);
                }
                else
                {
                    var list = new List<byte>();
                    for (int i = 0; i < payload.Length; i++)
                    {
                        if (payload[i] == '_') list.Add((byte)' ');
                        else if (payload[i] == '=' && i + 2 < payload.Length &&
                                 byte.TryParse(payload.Substring(i + 1, 2), NumberStyles.HexNumber, null, out byte b))
                        {
                            list.Add(b);
                            i += 2;
                        }
                        else list.Add((byte)payload[i]);
                    }
                    bytes = list.ToArray();
                }

                if (charset.StartsWith("utf-8", StringComparison.OrdinalIgnoreCase))
                    return Encoding.UTF8.GetString(bytes);
                return DecodeTextSmart(bytes, bytes.Length);
            }
            catch { return m.Value; }
        }, RegexOptions.IgnoreCase);
    }

    public static string RenderMarkdownToHtml(string path, bool darkTheme)
    {
        string md = ReadTextSmart(path, 256 * 1024);
        var lines = md.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var body = new StringBuilder();

        bool inCode = false;
        var codeBuf = new StringBuilder();
        bool inList = false;
        string listTag = "ul";
        bool inQuote = false;
        bool inTable = false;
        bool tableHeaderDone = false;

        void CloseOpenBlocks()
        {
            if (inList) { body.AppendLine($"</{listTag}>"); inList = false; }
            if (inQuote) { body.AppendLine("</blockquote>"); inQuote = false; }
            if (inTable) { body.AppendLine("</tbody></table>"); inTable = false; tableHeaderDone = false; }
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                CloseOpenBlocks();
                if (!inCode)
                {
                    inCode = true;
                    codeBuf.Clear();
                }
                else
                {
                    inCode = false;
                    body.AppendLine($"<pre><code>{WebUtility.HtmlEncode(codeBuf.ToString().TrimEnd('\n'))}</code></pre>");
                }
                continue;
            }
            if (inCode)
            {
                codeBuf.AppendLine(line);
                continue;
            }

            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                CloseOpenBlocks();
                continue;
            }

            // Horizontal rule
            if (Regex.IsMatch(trimmed, @"^(-{3,}|\*{3,}|_{3,})$"))
            {
                CloseOpenBlocks();
                body.AppendLine("<hr/>");
                continue;
            }

            // Headings
            var hm = Regex.Match(line, @"^(#{1,6})\s+(.+)$");
            if (hm.Success)
            {
                CloseOpenBlocks();
                int level = hm.Groups[1].Value.Length;
                body.AppendLine($"<h{level}>{FormatMarkdownInline(hm.Groups[2].Value.Trim())}</h{level}>");
                continue;
            }

            // GFM pipe tables
            if (trimmed.StartsWith('|') && trimmed.EndsWith('|'))
            {
                if (!inTable)
                {
                    CloseOpenBlocks();
                    // Check if next line is separator row
                    if (i + 1 < lines.Length && Regex.IsMatch(lines[i + 1].Trim(), @"^\|[\s:\-\|]+\|$"))
                    {
                        inTable = true;
                        tableHeaderDone = false;
                        body.AppendLine("<table><thead><tr>");
                        foreach (var cell in SplitMarkdownTableRow(trimmed))
                            body.AppendLine($"<th>{FormatMarkdownInline(cell)}</th>");
                        body.AppendLine("</tr></thead><tbody>");
                        i++; // skip separator
                        tableHeaderDone = true;
                        continue;
                    }
                }
                else if (tableHeaderDone)
                {
                    body.AppendLine("<tr>");
                    foreach (var cell in SplitMarkdownTableRow(trimmed))
                        body.AppendLine($"<td>{FormatMarkdownInline(cell)}</td>");
                    body.AppendLine("</tr>");
                    continue;
                }
            }
            else if (inTable)
            {
                body.AppendLine("</tbody></table>");
                inTable = false;
                tableHeaderDone = false;
            }

            // Blockquote
            if (trimmed.StartsWith('>'))
            {
                if (inList) { body.AppendLine($"</{listTag}>"); inList = false; }
                if (!inQuote) { body.AppendLine("<blockquote>"); inQuote = true; }
                string qContent = trimmed.Length > 1 ? trimmed[1..].TrimStart() : string.Empty;
                body.AppendLine($"<p>{FormatMarkdownInline(qContent)}</p>");
                continue;
            }
            else if (inQuote)
            {
                body.AppendLine("</blockquote>");
                inQuote = false;
            }

            // Task / unordered list
            var ulm = Regex.Match(line, @"^\s*[-*+]\s+(.+)$");
            if (ulm.Success)
            {
                if (!inList || listTag != "ul") { CloseOpenBlocks(); body.AppendLine("<ul>"); inList = true; listTag = "ul"; }
                string content = ulm.Groups[1].Value;
                if (content.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                    body.AppendLine($"<li class=\"task\"><input type=\"checkbox\" checked disabled/> {FormatMarkdownInline(content[4..])}</li>");
                else if (content.StartsWith("[ ] ", StringComparison.Ordinal))
                    body.AppendLine($"<li class=\"task\"><input type=\"checkbox\" disabled/> {FormatMarkdownInline(content[4..])}</li>");
                else
                    body.AppendLine($"<li>{FormatMarkdownInline(content)}</li>");
                continue;
            }

            // Ordered list
            var olm = Regex.Match(line, @"^\s*\d+\.\s+(.+)$");
            if (olm.Success)
            {
                if (!inList || listTag != "ol") { CloseOpenBlocks(); body.AppendLine("<ol>"); inList = true; listTag = "ol"; }
                body.AppendLine($"<li>{FormatMarkdownInline(olm.Groups[1].Value)}</li>");
                continue;
            }

            CloseOpenBlocks();
            body.AppendLine($"<p>{FormatMarkdownInline(line)}</p>");
        }

        if (inCode) body.AppendLine($"<pre><code>{WebUtility.HtmlEncode(codeBuf.ToString())}</code></pre>");
        CloseOpenBlocks();

        string bg = darkTheme ? "#111827" : "#ffffff";
        string fg = darkTheme ? "#e5e7eb" : "#1f2937";
        string muted = darkTheme ? "#9ca3af" : "#6b7280";
        string border = darkTheme ? "#374151" : "#e5e7eb";
        string codeBg = darkTheme ? "#1f2937" : "#f3f4f6";
        string accent = darkTheme ? "#22d3ee" : "#0284c7";
        string heading = darkTheme ? "#f5c451" : "#0f172a";

        return $$"""
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8"/>
<style>
  :root { color-scheme: {{(darkTheme ? "dark" : "light")}}; }
  body { margin: 0; padding: 22px 26px 32px; background: {{bg}}; color: {{fg}};
         font-family: "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif; font-size: 14px; line-height: 1.72; }
  h1, h2, h3, h4, h5, h6 { color: {{heading}}; margin: 1.15em 0 0.45em; line-height: 1.35; }
  h1 { font-size: 1.65em; border-bottom: 1px solid {{border}}; padding-bottom: 0.3em; }
  h2 { font-size: 1.35em; border-bottom: 1px solid {{border}}; padding-bottom: 0.22em; }
  p { margin: 0.55em 0; }
  a { color: {{accent}}; text-decoration: none; }
  a:hover { text-decoration: underline; }
  code { background: {{codeBg}}; padding: 1.5px 5px; border-radius: 4px; font-family: Consolas, monospace; font-size: 0.9em; }
  pre { background: {{codeBg}}; border: 1px solid {{border}}; border-radius: 8px; padding: 12px 14px; overflow-x: auto; line-height: 1.5; }
  pre code { background: transparent; padding: 0; }
  blockquote { margin: 0.7em 0; padding: 6px 14px; border-left: 3.5px solid {{accent}}; background: {{codeBg}}; color: {{muted}}; border-radius: 0 6px 6px 0; }
  table { border-collapse: collapse; width: 100%; margin: 0.8em 0; font-size: 13px; }
  th, td { border: 1px solid {{border}}; padding: 7px 10px; text-align: left; }
  th { background: {{codeBg}}; font-weight: 600; }
  hr { border: 0; border-top: 1px solid {{border}}; margin: 1.2em 0; }
  ul, ol { padding-left: 1.5em; margin: 0.5em 0; }
  li.task { list-style: none; margin-left: -1.1em; }
</style>
</head>
<body>
{{body}}
</body>
</html>
""";
    }

    private static string[] SplitMarkdownTableRow(string row)
        => row.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();

    private static string FormatMarkdownInline(string text)
    {
        string html = WebUtility.HtmlEncode(text);
        html = Regex.Replace(html, @"`([^`]+)`", "<code>$1</code>");
        html = Regex.Replace(html, @"\*\*([^*]+)\*\*", "<strong>$1</strong>");
        html = Regex.Replace(html, @"~~([^~]+)~~", "<del>$1</del>");
        html = Regex.Replace(html, @"(?<!\*)\*([^*]+)\*(?!\*)", "<em>$1</em>");
        html = Regex.Replace(html, @"\[([^\]]+)\]\((https?://[^\s\)]+)\)", "<a href=\"$2\">$1</a>");
        return html;
    }

    /// <summary>
    /// Zero-dependency parser for OpenDocument files (.odt / .ods / .odp) used by LibreOffice / WPS.
    /// </summary>
    public static string ParseOpenDocument(string path, int maxChars = 40000)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var entry = zip.GetEntry("content.xml");
        if (entry == null) return "未找到开放文档正文内容（content.xml）";

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        var sb = new StringBuilder();

        foreach (var el in doc.Descendants())
        {
            if (sb.Length >= maxChars)
            {
                sb.AppendLine("\n... (文档较长，仅快速预览前 40,000 字，按 Enter 用默认软件查看完整内容)");
                break;
            }

            string local = el.Name.LocalName;
            if (local == "table-row")
            {
                var cells = el.Elements()
                    .Where(c => c.Name.LocalName is "table-cell" or "covered-table-cell")
                    .Select(c => string.Concat(c.Descendants().Where(d => d.Name.LocalName == "p").Select(p => p.Value.Trim())).Trim())
                    .ToList();
                while (cells.Count > 0 && string.IsNullOrEmpty(cells[^1])) cells.RemoveAt(cells.Count - 1);
                if (cells.Count > 0) sb.AppendLine(string.Join("  |  ", cells));
            }
            else if ((local is "p" or "h") && !el.Ancestors().Any(a => a.Name.LocalName == "table-row"))
            {
                string line = el.Value.TrimEnd();
                if (!string.IsNullOrWhiteSpace(line))
                {
                    if (local == "h") sb.AppendLine($"【{line}】");
                    else sb.AppendLine(line);
                }
            }
        }

        return sb.Length > 0 ? sb.ToString() : "（开放文档为空或仅包含图片对象）";
    }
}
