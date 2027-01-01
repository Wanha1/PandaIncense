using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using DeskWorkbench.Services;

namespace DeskWorkbench.Tests;

/// <summary>
/// Statistical BenchmarkDotNet suite (run manually with BenchmarkRunner.Run<PerformanceBenchmarks>()).
/// Measures throughput and managed allocations of PandaIncense core parsers & Pinyin search.
/// </summary>
[MemoryDiagnoser]
public class PerformanceBenchmarks
{
    private TestCorpusFactory _corpus = null!;

    [GlobalSetup]
    public void Setup() => _corpus = new TestCorpusFactory();

    [GlobalCleanup]
    public void Cleanup() => _corpus.Dispose();

    [Benchmark]
    public object ParseXlsxWorkbook() => DocumentPreviewParser.ParseExcelWorkbook(_corpus.XlsxPath);

    [Benchmark]
    public object ParseCsvUtf8() => DocumentPreviewParser.ParseCsvAsExcelWorkbook(_corpus.CsvUtf8Path);

    [Benchmark]
    public string RenderMarkdownHtml() => DocumentPreviewParser.RenderMarkdownToHtml(_corpus.MarkdownPath, darkTheme: true);

    [Benchmark]
    public string ParseZipListing() => DocumentPreviewParser.ParseZipArchive(_corpus.ZipPath);

    [Benchmark]
    public bool PinyinMatch() => PinyinHelper.MatchesQueryOrPinyin("2027年度目标与作战计划-西河(修订建议版).docx", "xhxd");
}
