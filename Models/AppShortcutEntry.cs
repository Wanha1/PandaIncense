using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace DeskWorkbench.Models;

public enum SystemShortcutKind
{
    None = 0,
    ThisPC = 1,
    RecycleBin = 2
}

public class AppShortcutEntry : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private ImageSource? _icon;

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (_displayName != value)
            {
                _displayName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TooltipText));
            }
        }
    }

    public string FullPath { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public bool IsPublic { get; set; }
    public SystemShortcutKind SystemKind { get; set; } = SystemShortcutKind.None;
    public bool IsSystem => SystemKind != SystemShortcutKind.None;
    public string Category { get; set; } = "常用";

    public string OrderKey => SystemKind switch
    {
        SystemShortcutKind.ThisPC => "SYS:ThisPC",
        SystemShortcutKind.RecycleBin => "SYS:RecycleBin",
        _ => "FILE:" + Path.GetFileName(FullPath)
    };

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (!ReferenceEquals(_icon, value))
            {
                _icon = value;
                OnPropertyChanged();
            }
        }
    }

    public string TooltipText
    {
        get
        {
            if (SystemKind == SystemShortcutKind.ThisPC) return "此电脑\n双击打开计算机与磁盘驱动器";
            if (SystemKind == SystemShortcutKind.RecycleBin) return "回收站\n双击打开 · 支持拖入文件删除 · 右键可清空";
            var src = IsPublic ? "公共桌面" : "用户桌面";
            return string.IsNullOrWhiteSpace(TargetPath)
                ? $"{DisplayName}\n来源: {src}\n路径: {FullPath}\n提示: 可按住拖动自由排序 · F2 重命名"
                : $"{DisplayName}\n来源: {src}\n目标: {TargetPath}\n提示: 可按住拖动自由排序 · F2 重命名";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
