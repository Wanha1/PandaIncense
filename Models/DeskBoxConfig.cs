namespace DeskWorkbench.Models;

public class DeskBoxConfig
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>Recent | Desktop | Downloads | Folder</summary>
    public string Kind { get; set; } = "Recent";
    public string? FolderPath { get; set; }

    public double Left { get; set; } = 220;
    public double Top { get; set; } = 8;
    public double Width { get; set; } = 420;
    public double Height { get; set; } = 660;

    /// <summary>Fences-style roll-up state (collapses into sleek title bar in place)</summary>
    public bool IsRolledUp { get; set; } = true;

    /// <summary>Automatically roll up when mouse leaves the box</summary>
    public bool AutoRollUpOnLeave { get; set; } = true;

    /// <summary>Delay in milliseconds before auto-hiding after cursor leaves (0 = immediate)</summary>
    public int AutoHideDelayMs { get; set; } = 400;

    /// <summary>None | Top | Right</summary>
    public string EdgeDockMode { get; set; } = "None";

    public string SubFilter { get; set; } = "ALL";
    /// <summary>List | Grid</summary>
    public string ViewMode { get; set; } = "List";
    public bool IsVisible { get; set; } = true;

    public string AccentHex => Kind switch
    {
        "Recent" => "#22D3EE",
        "Desktop" => "#F5C451",
        "Downloads" => "#F43F5E",
        _ => "#A855F7"
    };

    public string DaoTitlePrefix => Kind switch
    {
        "Recent" => "玉清",
        "Desktop" => "上清",
        "Downloads" => "太清",
        _ => "洞天"
    };
}
