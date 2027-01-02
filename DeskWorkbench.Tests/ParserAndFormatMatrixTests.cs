using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using DeskWorkbench.Services;
using Shouldly;

namespace DeskWorkbench.Tests;

public sealed class ParserAndFormatMatrixTests : IClassFixture<TestCorpusFactory>
{
    private readonly TestCorpusFactory _corpus;

    public ParserAndFormatMatrixTests(TestCorpusFactory corpus)
    {
        _corpus = corpus;
    }

    private static T RunOnSta<T>(Func<T> func)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(15)).ShouldBeTrue("STA thread timed out");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    [Fact]
    public void Docx_Preserves_RedHeader_Alignment_EmbeddedImage_And_MergedTable()
    {
        RunOnSta(() =>
        {
            var doc = DocumentPreviewParser.BuildWordFlowDocument(_corpus.DocxPath, darkTheme: true);
            doc.Blocks.Count.ShouldBeGreaterThanOrEqualTo(3);

            var firstPara = doc.Blocks.OfType<Paragraph>().First();
            firstPara.TextAlignment.ShouldBe(TextAlignment.Center);
            var firstRun = firstPara.Inlines.OfType<Run>().First();
            firstRun.Text.ShouldContain("西河种猪场年度文件红头通知");
            var brush = firstRun.Foreground.ShouldBeOfType<SolidColorBrush>();
            brush.Color.ShouldBe(System.Windows.Media.Color.FromRgb(0xC0, 0x00, 0x00));

            // Embedded PNG image block
            doc.Blocks.OfType<BlockUIContainer>()
                .Any(c => c.Child is System.Windows.Controls.Image img && img.Source != null)
                .ShouldBeTrue("Embedded image should render as BlockUIContainer");

            // Merged table with gridSpan=2
            var table = doc.Blocks.OfType<Table>().First();
            var headerCell = table.RowGroups[0].Rows[0].Cells[0];
            headerCell.ColumnSpan.ShouldBe(2);
            headerCell.Background.ShouldNotBeNull();
            return true;
        });
    }

    [Fact]
    public void Xlsx_SkipsHiddenSheet_SelectsActiveTab_AndFormatsDatePercentThousands()
    {
        var wb = DocumentPreviewParser.ParseExcelWorkbook(_corpus.XlsxPath);
        wb.Sheets.Count.ShouldBe(2);
        wb.Sheets.Select(s => s.SheetName).ShouldNotContain("隐藏底表");
        wb.Sheets[wb.ActiveSheetIndex].SheetName.ShouldBe("汇总");

        var dt = wb.Sheets[wb.ActiveSheetIndex].Table;
        dt.Rows.Count.ShouldBe(2);
        dt.Rows[1][0].ToString().ShouldBe("2026-01-01");
        dt.Rows[1][1].ToString().ShouldBe("85.6%");
        dt.Rows[1][2].ToString().ShouldBe("123,456.78");
    }

    [Fact]
    public void Pptx_ExtractsAllSlidesText()
    {
        string text = DocumentPreviewParser.ParsePowerPoint(_corpus.PptxPath);
        text.ShouldContain("第 1 页");
        text.ShouldContain("第 3 页");
        text.ShouldContain("幻灯片标题 Slide 2");
    }

    [Fact]
    public void Pptx_ExtractsSlideImages_And_WordStreamingModelWorksOffUi()
    {
        // Background-safe streaming PPT model with embedded raster image extraction
        var pptModel = DocumentPreviewParser.ParsePowerPointPreviewModel(_corpus.PptxPath);
        pptModel.TotalSlides.ShouldBe(3);
        pptModel.ImagesCount.ShouldBeGreaterThan(0);
        pptModel.Slides[0].Images.Count.ShouldBe(1);

        // Background-safe streaming Word model preserves red-header, embedded image, and merged table
        var wordModel = DocumentPreviewParser.ParseWordPreviewModel(_corpus.DocxPath);
        wordModel.Blocks.Count.ShouldBeGreaterThanOrEqualTo(3);
        wordModel.Blocks.Any(b => b.Paragraph != null && b.Paragraph.Images.Count == 1).ShouldBeTrue();
        wordModel.Blocks.Any(b => b.Table != null && b.Table.Rows[0][0].ColumnSpan == 2).ShouldBeTrue();
    }

    [Fact]
    public void Csv_Utf8_HandlesBom_QuotedCommas_AndEscapedQuotes()
    {
        var wb = DocumentPreviewParser.ParseCsvAsExcelWorkbook(_corpus.CsvUtf8Path);
        var dt = wb.Sheets[0].Table;
        dt.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName).ToArray().ShouldBe(new[] { "场区", "备注", "金额" });
        dt.Rows[0][0].ToString().ShouldBe("西河,总场");
        dt.Rows[0][1].ToString().ShouldBe("含\"引号\"");
        dt.Rows[0][2].ToString().ShouldBe("12345");
    }

    [Fact]
    public void Csv_Gbk_DecodesChineseProperly()
    {
        var wb = DocumentPreviewParser.ParseCsvAsExcelWorkbook(_corpus.CsvGbkPath);
        var dt = wb.Sheets[0].Table;
        dt.Columns[0].ColumnName.ShouldBe("姓名");
        dt.Rows[0][0].ToString().ShouldBe("张三");
        dt.Rows[0][1].ToString().ShouldBe("种猪部");
    }

    [Fact]
    public void Tsv_ParsesTabDelimitedColumns()
    {
        var wb = DocumentPreviewParser.ParseCsvAsExcelWorkbook(_corpus.TsvPath);
        var dt = wb.Sheets[0].Table;
        dt.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName).ToArray().ShouldBe(new[] { "ColA", "ColB" });
        dt.Rows[0][0].ToString().ShouldBe("100");
        dt.Rows[0][1].ToString().ShouldBe("200");
    }

    [Fact]
    public void Markdown_RendersGfmElements_AndEscapesXssScript()
    {
        string html = DocumentPreviewParser.RenderMarkdownToHtml(_corpus.MarkdownPath, darkTheme: true);
        html.ShouldContain("<h1>测试标题</h1>");
        html.ShouldContain("<table><thead>");
        html.ShouldContain("<pre><code>");
        html.ShouldContain("<input type=\"checkbox\" checked disabled/>");
        html.ShouldContain("<blockquote>");
        html.ShouldNotContain("<script>alert('xss')</script>");
        html.ShouldContain("&lt;script&gt;");
    }

    [Fact]
    public void Archives_Zip_Tar_TarGz_ListEntries()
    {
        DocumentPreviewParser.ParseArchiveGeneric(_corpus.ZipPath).ShouldContain("folder/readme.txt");
        DocumentPreviewParser.ParseArchiveGeneric(_corpus.TarPath).ShouldContain("hello_tar.txt");
        DocumentPreviewParser.ParseArchiveGeneric(_corpus.TarGzPath).ShouldContain("nested/hello_gz.txt");
    }

    [Fact]
    public void ApplePages_ExtractsThumbnailImage()
    {
        RunOnSta(() =>
        {
            var bmp = DocumentPreviewParser.TryExtractAppleIWorkPreviewImage(_corpus.PagesPath);
            bmp.ShouldNotBeNull();
            bmp!.PixelWidth.ShouldBeGreaterThan(0);
            return true;
        });
    }

    [Fact]
    public void XMind_ExtractsThumbnail_AndFallsBackToContentJsonOutline()
    {
        RunOnSta(() =>
        {
            var bmp = DocumentPreviewParser.TryExtractXMindPreviewImage(_corpus.XMindThumbPath);
            bmp.ShouldNotBeNull();
            bmp!.PixelWidth.ShouldBeGreaterThan(0);
            return true;
        });

        string outline = DocumentPreviewParser.ParseXMindOutline(_corpus.XMindOutlinePath);
        outline.ShouldContain("战略规划");
        outline.ShouldContain("2027年目标");
        outline.ShouldContain("种猪场提质");
        outline.ShouldContain("成本下降");
    }

    [Fact]
    public void Eml_DecodesRfc2047Subject_AndStripsHtmlBody()
    {
        string text = DocumentPreviewParser.ParseEmlPreview(_corpus.EmlPath);
        text.ShouldContain("西河月度汇报邮件");
        text.ShouldContain("sender@example.com");
        text.ShouldContain("这是邮件正文内容。");
        text.ShouldNotContain("<html>");
    }

    [Fact]
    public void Wps_DetectsZipVsOle2_AndExtractsChineseFilteringNoise()
    {
        DocumentPreviewParser.DetectFileContainerKind(_corpus.WpsZipPath).ShouldBe("ZIP");
        DocumentPreviewParser.DetectFileContainerKind(_corpus.WpsOle2Path).ShouldBe("OLE2");

        string text = DocumentPreviewParser.ExtractLegacyBinaryPreviewText(_corpus.WpsOle2Path);
        text.ShouldContain("关于2027年生产计划调整的重要通知");
        text.ShouldNotContain("Root Entry");
        text.ShouldContain("文档文字速览（兼容模式）");
    }

    [Fact]
    public void Adversarial_EmptyAndCorruptFiles_AreDetectedCleanly()
    {
        DocumentPreviewParser.DetectFileContainerKind(_corpus.EmptyXlsxPath).ShouldBe("OTHER");
        DocumentPreviewParser.DetectFileContainerKind(_corpus.CorruptXlsxPath).ShouldBe("OTHER");
        DocumentPreviewParser.TryExtractAppleIWorkPreviewImage(_corpus.EmptyZipPath).ShouldBeNull();
        DocumentPreviewParser.TryExtractXMindPreviewImage(_corpus.CorruptZipPath).ShouldBeNull();

        // Encrypted OLE2 .xlsx is now explicitly classified as OLE2_ENCRYPTED (no InvalidDataException crash in UI)
        DocumentPreviewParser.DetectFileContainerKind(_corpus.FakeOle2XlsxPath).ShouldBe("OLE2_ENCRYPTED");

        // ERP-exported HTML tables disguised as .xls/.xlsx are now classified as HTML for clean WebView2 table rendering
        DocumentPreviewParser.DetectFileContainerKind(_corpus.ErpHtmlDisguisedXlsxPath).ShouldBe("HTML");
        DocumentPreviewParser.DetectFileContainerKind(_corpus.ErpHtmlDisguisedXlsPath).ShouldBe("HTML");

        // Direct parser boundary checks on corrupted ZIP containers
        Should.Throw<InvalidDataException>(() => DocumentPreviewParser.ParseExcelWorkbook(_corpus.CorruptXlsxPath));
        Should.Throw<InvalidDataException>(() => DocumentPreviewParser.ParseWord(_corpus.EmptyDocxPath));
    }

    [Fact]
    public void OpenDocument_Odt_ExtractsHeadingParagraphAndTableZeroInstall()
    {
        string text = DocumentPreviewParser.ParseOpenDocument(_corpus.OdtPath);
        text.ShouldContain("开放文档测试标题");
        text.ShouldContain("无需安装 LibreOffice 也能直接秒看正文内容。");
        text.ShouldContain("场区  |  西河");
    }

    [Fact]
    public void ShellPreviewHost_DoesNotFallbackWpsToOfficeClsid_AndHandlesTemplates()
    {
        // .wps/.et/.dps must never silently map to Microsoft Office CLSIDs
        ShellPreviewHost.FindPreviewHandlerClsid(".wps").ShouldBeNull();
        ShellPreviewHost.FindPreviewHandlerClsid(".et").ShouldBeNull();
        ShellPreviewHost.FindPreviewHandlerClsid(".dps").ShouldBeNull();
        // Calling on unknown extensions must never throw
        ShellPreviewHost.FindPreviewHandlerClsid(".definitely_unknown_ext_xyz").ShouldBeNull();
    }

    [Fact]
    public void LargeHtml_FileExceedsLegacy50KbMonacoLimit()
    {
        new FileInfo(_corpus.Html120KbPath).Length.ShouldBeGreaterThan(50 * 1024);
    }
}
