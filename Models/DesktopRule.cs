namespace DeskWorkbench.Models;

/// <summary>
/// Fences-style auto-classification rule for organizing desktop files into target subfolders
/// by file extension and/or filename keywords.
/// </summary>
public sealed class DesktopRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    /// <summary>Semicolon-separated extensions (e.g. ".pdf;.docx;.xlsx")</summary>
    public string Extensions { get; set; } = string.Empty;
    /// <summary>Semicolon-separated filename keywords (e.g. "合同;报价;发票")</summary>
    public string Keywords { get; set; } = string.Empty;
    /// <summary>Relative subfolder name under Desktop (e.g. "01_文档表格") or absolute directory path</summary>
    public string TargetFolder { get; set; } = string.Empty;
}
