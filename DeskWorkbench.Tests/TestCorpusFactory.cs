using System.Drawing;
using System.Drawing.Imaging;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DeskWorkbench.Tests;

/// <summary>
/// Deterministic temp-folder test corpus generator producing valid + adversarial dirty files
/// covering all 20+ formats supported (and challenged) by PandaIncense.
/// </summary>
public sealed class TestCorpusFactory : IDisposable
{
    public string RootDir { get; }

    public string DocxPath { get; }
    public string XlsxPath { get; }
    public string PptxPath { get; }
    public string CsvUtf8Path { get; }
    public string CsvGbkPath { get; }
    public string TsvPath { get; }
    public string MarkdownPath { get; }
    public string Html120KbPath { get; }
    public string SvgPath { get; }
    public string PdfPath { get; }
    public string TxtPath { get; }
    public string ZipPath { get; }
    public string TarPath { get; }
    public string TarGzPath { get; }
    public string PagesPath { get; }
    public string XMindThumbPath { get; }
    public string XMindOutlinePath { get; }
    public string EmlPath { get; }
    public string WpsZipPath { get; }
    public string WpsOle2Path { get; }
    public string PngSmallPath { get; }
    public string PngLarge1080pPath { get; }
    public string RtfPath { get; }
    public string OdtPath { get; }

    // Adversarial / Real-World Dirty Files
    public string FakeOle2XlsxPath { get; }
    public string ErpHtmlDisguisedXlsPath { get; }
    public string ErpHtmlDisguisedXlsxPath { get; }
    public string EmptyDocxPath { get; }
    public string EmptyXlsxPath { get; }
    public string EmptyPdfPath { get; }
    public string EmptyZipPath { get; }
    public string EmptyPngPath { get; }
    public string CorruptDocxPath { get; }
    public string CorruptXlsxPath { get; }
    public string CorruptZipPath { get; }
    public string CorruptPngPath { get; }

    public TestCorpusFactory()
    {
        RootDir = Path.Combine(Path.GetTempPath(), $"PandaIncense_QA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(RootDir);

        PngSmallPath = CreatePng("sample_small.png", 64, 64, Color.DeepSkyBlue);
        PngLarge1080pPath = CreatePng("sample_1080p.png", 1920, 1080, Color.DarkSlateBlue);

        DocxPath = CreateDocx("sample_redheader.docx", PngSmallPath);
        XlsxPath = CreateXlsx("sample_multish.xlsx");
        PptxPath = CreatePptx("sample_deck.pptx", PngSmallPath);
        CsvUtf8Path = CreateCsvUtf8("sample_utf8.csv");
        CsvGbkPath = CreateCsvGbk("sample_gbk.csv");
        TsvPath = CreateTsv("sample.tsv");
        MarkdownPath = CreateMarkdown("sample_doc.md");
        Html120KbPath = CreateLargeHtml("sample_report_120kb.html");
        SvgPath = CreateSvg("sample_vector.svg");
        PdfPath = CreateMinimalPdf("sample_page.pdf");
        TxtPath = CreateTxt("sample_note.txt");
        ZipPath = CreateZip("sample_archive.zip");
        TarPath = CreateTar("sample_archive.tar");
        TarGzPath = CreateTarGz("sample_archive.tar.gz");
        PagesPath = CreateApplePages("sample_apple.pages");
        XMindThumbPath = CreateXMindWithThumb("sample_with_thumb.xmind", PngSmallPath);
        XMindOutlinePath = CreateXMindOutlineOnly("sample_outline_only.xmind");
        EmlPath = CreateEml("sample_mail.eml");
        WpsZipPath = CreateDocx("sample_openxml.wps", PngSmallPath);
        WpsOle2Path = CreateOle2Wps("sample_binary.wps");
        RtfPath = CreateRtf("sample_note.rtf");
        OdtPath = CreateOdt("sample_open.odt");

        // Adversarial / dirty files matching real-world findings on user PCs
        FakeOle2XlsxPath = CreateFakeOle2File("encrypted_or_renamed.xlsx");
        ErpHtmlDisguisedXlsPath = CreateErpHtmlExcel("erp_export.xls");
        ErpHtmlDisguisedXlsxPath = CreateErpHtmlExcel("erp_export.xlsx");

        EmptyDocxPath = CreateRaw("empty.docx", Array.Empty<byte>());
        EmptyXlsxPath = CreateRaw("empty.xlsx", Array.Empty<byte>());
        EmptyPdfPath = CreateRaw("empty.pdf", Array.Empty<byte>());
        EmptyZipPath = CreateRaw("empty.zip", Array.Empty<byte>());
        EmptyPngPath = CreateRaw("empty.png", Array.Empty<byte>());

        byte[] junk = Encoding.UTF8.GetBytes("NOT_A_VALID_FILE_HEADER_1234567890_CORRUPT");
        CorruptDocxPath = CreateRaw("corrupt.docx", junk);
        CorruptXlsxPath = CreateRaw("corrupt.xlsx", junk);
        CorruptZipPath = CreateRaw("corrupt.zip", junk);
        CorruptPngPath = CreateRaw("corrupt.png", junk);
    }

    private string CreateRaw(string name, byte[] bytes)
    {
        string p = Path.Combine(RootDir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private string CreatePng(string name, int w, int h, Color baseColor)
    {
        string p = Path.Combine(RootDir, name);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(baseColor);
            using var brush = new SolidBrush(Color.Gold);
            g.FillEllipse(brush, w / 4, h / 4, w / 2, h / 2);
        }
        bmp.Save(p, ImageFormat.Png);
        return p;
    }

    private string CreateDocx(string name, string embeddedPngPath)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipText(zip, "word/_rels/document.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image1.png"/>
            </Relationships>
            """);

        var imgEntry = zip.CreateEntry("word/media/image1.png");
        using (var es = imgEntry.Open())
        using (var src = File.OpenRead(embeddedPngPath))
        {
            src.CopyTo(es);
        }

        WriteZipText(zip, "word/document.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
                        xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"
                        xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <w:body>
                <w:p>
                  <w:pPr><w:jc w:val="center"/></w:pPr>
                  <w:r>
                    <w:rPr><w:b/><w:sz w:val="36"/><w:color w:val="C00000"/></w:rPr>
                    <w:t>西河种猪场年度文件红头通知</w:t>
                  </w:r>
                </w:p>
                <w:p>
                  <w:r>
                    <w:drawing><a:blip r:embed="rId1"/></w:drawing>
                  </w:r>
                </w:p>
                <w:tbl>
                  <w:tr>
                    <w:tc>
                      <w:tcPr><w:gridSpan w:val="2"/><w:shd w:fill="D9E1F2"/></w:tcPr>
                      <w:p><w:r><w:t>合并表头标题</w:t></w:r></w:p>
                    </w:tc>
                  </w:tr>
                  <w:tr>
                    <w:tc><w:p><w:r><w:t>指标</w:t></w:r></w:p></w:tc>
                    <w:tc><w:p><w:r><w:t>12500</w:t></w:r></w:p></w:tc>
                  </w:tr>
                </w:tbl>
              </w:body>
            </w:document>
            """);

        return p;
    }

    private string CreateXlsx(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipText(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
              <Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>
            </Types>
            """);

        WriteZipText(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);

        WriteZipText(zip, "xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <bookViews><workbookView activeTab="2"/></bookViews>
              <sheets>
                <sheet name="隐藏底表" sheetId="1" state="hidden" r:id="rId1"/>
                <sheet name="明细" sheetId="2" r:id="rId2"/>
                <sheet name="汇总" sheetId="3" r:id="rId3"/>
              </sheets>
            </workbook>
            """);

        WriteZipText(zip, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Target="worksheets/sheet2.xml"/>
              <Relationship Id="rId3" Target="worksheets/sheet3.xml"/>
            </Relationships>
            """);

        WriteZipText(zip, "xl/sharedStrings.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <si><t>日期</w:t></si>
            </sst>
            """.Replace("</w:t>", "</t>"));

        // Styles: xf[0]=General, xf[1]=date(14), xf[2]=percent(10), xf[3]=thousands(4)
        WriteZipText(zip, "xl/styles.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <numFmts count="0"/>
              <cellXfs count="4">
                <xf numFmtId="0"/>
                <xf numFmtId="14"/>
                <xf numFmtId="10"/>
                <xf numFmtId="4"/>
              </cellXfs>
            </styleSheet>
            """);

        WriteZipText(zip, "xl/worksheets/sheet1.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>HIDDEN_DATA</t></is></c></row></sheetData>
            </worksheet>
            """);

        WriteZipText(zip, "xl/worksheets/sheet2.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>明细行1</t></is></c></row></sheetData>
            </worksheet>
            """);

        // 46023 == 2026-01-01
        WriteZipText(zip, "xl/worksheets/sheet3.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="s"><v>0</v></c>
                  <c r="B1" t="inlineStr"><is><t>完成率</t></is></c>
                  <c r="C1" t="inlineStr"><is><t>金额</t></is></c>
                </row>
                <row r="2">
                  <c r="A2" s="1"><v>46023</v></c>
                  <c r="B2" s="2"><v>0.856</v></c>
                  <c r="C2" s="3"><v>123456.78</v></c>
                </row>
              </sheetData>
            </worksheet>
            """);

        return p;
    }

    private string CreatePptx(string name, string embeddedPngPath)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var imgEntry = zip.CreateEntry("ppt/media/image1.png");
        using (var es = imgEntry.Open())
        using (var src = File.OpenRead(embeddedPngPath))
        {
            src.CopyTo(es);
        }

        WriteZipText(zip, "ppt/slides/_rels/slide1.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="../media/image1.png"/>
            </Relationships>
            """);

        for (int i = 1; i <= 3; i++)
        {
            string imgXml = i == 1 ? "<p:pic><p:blipFill><a:blip r:embed=\"rId1\"/></p:blipFill></p:pic>" : string.Empty;
            WriteZipText(zip, $"ppt/slides/slide{i}.xml", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                       xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"
                       xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
                  <p:cSld><p:spTree><p:sp><p:txBody>
                    <a:p><a:r><a:t>第{i}页 幻灯片标题 Slide {i}</a:t></a:r></a:p>
                  </p:txBody></p:sp>{imgXml}</p:spTree></p:cSld>
                </p:sld>
                """);
        }
        return p;
    }

    private string CreateCsvUtf8(string name)
    {
        string p = Path.Combine(RootDir, name);
        string content = "场区,备注,金额\r\n\"西河,总场\",\"含\"\"引号\"\"\",12345\r\n光荣,正常,6789\r\n";
        File.WriteAllText(p, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return p;
    }

    private string CreateCsvGbk(string name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string p = Path.Combine(RootDir, name);
        string content = "姓名,部门,绩效\r\n张三,种猪部,98\r\n李四,生产部,92\r\n";
        File.WriteAllText(p, content, Encoding.GetEncoding(936));
        return p;
    }

    private string CreateTsv(string name)
    {
        string p = Path.Combine(RootDir, name);
        File.WriteAllText(p, "ColA\tColB\n100\t200\n", new UTF8Encoding(false));
        return p;
    }

    private string CreateMarkdown(string name)
    {
        string p = Path.Combine(RootDir, name);
        string md = """
            # 测试标题

            - [x] 已完成项
            - [ ] 待办项

            > 引用段落

            | 指标 | 数值 |
            | --- | --- |
            | 断奶数 | 200612 |

            ```csharp
            var x = 1 + 2;
            ```

            <script>alert('xss')</script>
            """;
        File.WriteAllText(p, md, new UTF8Encoding(false));
        return p;
    }

    private string CreateLargeHtml(string name)
    {
        string p = Path.Combine(RootDir, name);
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"/><title>120KB报表</title></head><body><h1>西河双场生产报表</h1><table>");
        for (int i = 0; i < 1600; i++)
        {
            sb.AppendLine($"<tr><td>行 {i}</td><td>西河种猪场数据单元</td><td>{i * 17.5:F2}</td></tr>");
        }
        sb.AppendLine("</table></body></html>");
        File.WriteAllText(p, sb.ToString(), new UTF8Encoding(false));
        return p;
    }

    private string CreateSvg(string name)
    {
        string p = Path.Combine(RootDir, name);
        File.WriteAllText(p, """
            <svg xmlns="http://www.w3.org/2000/svg" width="200" height="120" viewBox="0 0 200 120">
              <rect width="200" height="120" rx="12" fill="#0f172a"/>
              <circle cx="100" cy="60" r="34" fill="#22d3ee"/>
              <text x="100" y="66" text-anchor="middle" fill="#f5c451" font-size="16">熊猫</text>
            </svg>
            """, new UTF8Encoding(false));
        return p;
    }

    private string CreateMinimalPdf(string name)
    {
        string p = Path.Combine(RootDir, name);
        const string pdf =
            "%PDF-1.4\n" +
            "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 400 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >> endobj\n" +
            "4 0 obj << /Length 44 >> stream\nBT /F1 18 Tf 40 120 Td (PandaIncense QA) Tj ET\nendstream endobj\n" +
            "5 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj\n" +
            "trailer << /Root 1 0 R >>\n%%EOF\n";
        File.WriteAllText(p, pdf, Encoding.ASCII);
        return p;
    }

    private string CreateTxt(string name)
    {
        string p = Path.Combine(RootDir, name);
        File.WriteAllText(p, "熊猫烧香 QA 测试文本内容\nLine 2: Hello World\n", new UTF8Encoding(false));
        return p;
    }

    private string CreateZip(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteZipText(zip, "folder/readme.txt", "hello zip");
        WriteZipText(zip, "report.csv", "a,b\n1,2");
        return p;
    }

    private string CreateTar(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var writer = new TarWriter(fs, TarEntryFormat.Pax);
        var entry = new PaxTarEntry(TarEntryType.RegularFile, "hello_tar.txt")
        {
            DataStream = new MemoryStream(Encoding.UTF8.GetBytes("hello tar content"))
        };
        writer.WriteEntry(entry);
        return p;
    }

    private string CreateTarGz(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var gz = new GZipStream(fs, CompressionMode.Compress);
        using var writer = new TarWriter(gz, TarEntryFormat.Pax);
        var entry = new PaxTarEntry(TarEntryType.RegularFile, "nested/hello_gz.txt")
        {
            DataStream = new MemoryStream(Encoding.UTF8.GetBytes("hello tar.gz content"))
        };
        writer.WriteEntry(entry);
        return p;
    }

    private string CreateApplePages(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("QuickLook/Thumbnail.jpg");
        using var es = entry.Open();
        using var bmp = new Bitmap(120, 80);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Crimson);
        bmp.Save(es, ImageFormat.Jpeg);
        return p;
    }

    private string CreateXMindWithThumb(string name, string thumbPng)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("Thumbnails/thumbnail.png");
        using var es = entry.Open();
        using var src = File.OpenRead(thumbPng);
        src.CopyTo(es);
        return p;
    }

    private string CreateXMindOutlineOnly(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteZipText(zip, "content.json", """
            [{"title":"战略规划","rootTopic":{"title":"2027年目标","children":{"attached":[{"title":"种猪场提质"},{"title":"成本下降"}]}}}]
            """);
        return p;
    }

    private string CreateEml(string name)
    {
        string p = Path.Combine(RootDir, name);
        string subjB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("西河月度汇报邮件"));
        string eml =
            $"From: sender@example.com\r\n" +
            $"To: user@example.com\r\n" +
            $"Subject: =?UTF-8?B?{subjB64}?=\r\n" +
            $"Date: Fri, 01 Jan 2027 12:00:00 +0800\r\n" +
            "\r\n" +
            "<html><body><div>这是邮件正文内容。<br/>谢谢！</div></body></html>";
        File.WriteAllText(p, eml, new UTF8Encoding(false));
        return p;
    }

    private string CreateOle2Wps(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var ms = new MemoryStream();
        // OLE2 magic header D0 CF 11 E0 A1 B1 1A E1
        ms.Write(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
        ms.Write(new byte[24]);
        // Noise token that should be filtered out
        ms.Write(Encoding.Unicode.GetBytes("Root Entry"));
        ms.Write(new byte[8]);
        // Real Chinese sentence
        ms.Write(Encoding.Unicode.GetBytes("关于2027年生产计划调整的重要通知"));
        ms.Write(new byte[16]);
        File.WriteAllBytes(p, ms.ToArray());
        return p;
    }

    private string CreateFakeOle2File(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
        ms.Write(Encoding.Unicode.GetBytes("EncryptedPackage"));
        ms.Write(new byte[256]);
        File.WriteAllBytes(p, ms.ToArray());
        return p;
    }

    private string CreateErpHtmlExcel(string name)
    {
        string p = Path.Combine(RootDir, name);
        File.WriteAllText(p,
            "<html><body><table><tr><td>单位</td><td>数值</td></tr><tr><td>西河种猪场</td><td>98765</td></tr></table></body></html>",
            new UTF8Encoding(false));
        return p;
    }

    private string CreateRtf(string name)
    {
        string p = Path.Combine(RootDir, name);
        const string rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Microsoft YaHei UI;}}\f0\fs24 PandaIncense RTF Preview Test \par Line 2: Zero-Install Native Render\par}";
        File.WriteAllText(p, rtf, Encoding.ASCII);
        return p;
    }

    private string CreateOdt(string name)
    {
        string p = Path.Combine(RootDir, name);
        using var fs = File.Create(p);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteZipText(zip, "mimetype", "application/vnd.oasis.opendocument.text");
        WriteZipText(zip, "content.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content
              xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
              xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
              xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0">
              <office:body>
                <office:text>
                  <text:h>开放文档测试标题</text:h>
                  <text:p>无需安装 LibreOffice 也能直接秒看正文内容。</text:p>
                  <table:table>
                    <table:table-row>
                      <table:table-cell><text:p>场区</text:p></table:table-cell>
                      <table:table-cell><text:p>西河</text:p></table:table-cell>
                    </table:table-row>
                  </table:table>
                </office:text>
              </office:body>
            </office:document-content>
            """);
        return p;
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        var e = zip.CreateEntry(entryName);
        using var s = e.Open();
        using var w = new StreamWriter(s, new UTF8Encoding(false));
        w.Write(content);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootDir)) Directory.Delete(RootDir, recursive: true);
        }
        catch { }
    }
}
