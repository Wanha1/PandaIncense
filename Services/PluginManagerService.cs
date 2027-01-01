using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

public sealed record PluginProbeResult(
    bool IsInstalled,
    bool IsRunning,
    string? ExecutablePath,
    string StatusText);

public sealed record PluginDescriptor(
    string Id,
    string Name,
    string Category,
    string Tagline,
    string ApproxSize,
    string License,
    string WingetId,
    string OfficialUrl,
    Func<PluginProbeResult> Probe,
    Func<string, bool>? TryLaunchBackground = null);

/// <summary>
/// Extensible efficiency plugin hub (v3.9.0):
/// Decouples optional third-party power tools (Everything, QuickLook, and future plugins)
/// from the tiny ~1.3 MB single-file PandaIncense EXE so each plugin installs from official sources,
/// avoids AV false positives, and updates/uninstalls independently.
/// </summary>
public static class PluginManagerService
{
    public static readonly string PluginsRootDir = Path.Combine(AppConfigService.ConfigDir, "Plugins");

    public static IReadOnlyList<PluginDescriptor> RegisteredPlugins { get; } =
    [
        new(
            Id: "everything",
            Name: "Everything",
            Category: "全盘搜索加速",
            Tagline: "直接读取 NTFS 索引，C/D/E 全盘文件毫秒级秒搜，自动融入抽屉与全局搜索。",
            ApproxSize: "~1.8 MB",
            License: "MIT 免费",
            WingetId: "voidtools.Everything",
            OfficialUrl: "https://www.voidtools.com/zh-cn/",
            Probe: ProbeEverything,
            TryLaunchBackground: LaunchEverythingBackground),
        new(
            Id: "quicklook",
            Name: "QuickLook",
            Category: "全格式空格预览",
            Tagline: "轻量专一，资源管理器与桌面统一按空格预览，可选装插件补齐裸机 Office/PDF/PSD。",
            ApproxSize: "~60 MB",
            License: "GPL-3.0 开源",
            WingetId: "QL-Win.QuickLook",
            OfficialUrl: "https://github.com/QL-Win/QuickLook/releases",
            Probe: ProbeQuickLook,
            TryLaunchBackground: LaunchQuickLookBackground),
        new(
            Id: "powertoys",
            Name: "PowerToys",
            Category: "微软官方预览与效率",
            Tagline: "微软官方出品，安装即给系统与熊猫烧香补齐 PDF / Markdown / SVG 原生原版预览。",
            ApproxSize: "~260 MB",
            License: "MIT 微软官方",
            WingetId: "Microsoft.PowerToys",
            OfficialUrl: "https://learn.microsoft.com/windows/powertoys/",
            Probe: ProbePowerToys,
            TryLaunchBackground: LaunchPowerToysBackground)
    ];

    public static PluginDescriptor? GetPlugin(string id)
        => RegisteredPlugins.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static PluginProbeResult ProbeEverything()
    {
        bool ipcRunning = SystemSearchService.FindEverythingIpcWindow() != IntPtr.Zero;
        string? exe = FindEverythingExecutable();
        if (ipcRunning)
        {
            return new PluginProbeResult(true, true, exe, "运行中 · 已无缝联动");
        }
        if (!string.IsNullOrWhiteSpace(exe))
        {
            return new PluginProbeResult(true, false, exe, "已安装 · 未在后台运行");
        }
        return new PluginProbeResult(false, false, null, "未安装（当前走 Windows 索引）");
    }

    public static PluginProbeResult ProbeQuickLook()
    {
        bool running = false;
        string? runningExe = null;
        try
        {
            var procs = Process.GetProcessesByName("QuickLook");
            if (procs.Length > 0)
            {
                running = true;
                try { runningExe = procs[0].MainModule?.FileName; } catch { }
            }
            foreach (var p in procs) p.Dispose();
        }
        catch { }

        string? exe = runningExe ?? NativeDesktopService.FindQuickLookExecutable();
        if (running)
        {
            return new PluginProbeResult(true, true, exe, "运行中 · 按空格直呼");
        }
        if (!string.IsNullOrWhiteSpace(exe))
        {
            return new PluginProbeResult(true, false, exe, "已安装 · 空格时自动调用");
        }
        return new PluginProbeResult(false, false, null, "未安装（当前用内置全能预览）");
    }

    public static PluginProbeResult ProbePowerToys()
    {
        bool running = false;
        string? runningExe = null;
        try
        {
            var procs = Process.GetProcessesByName("PowerToys");
            if (procs.Length > 0)
            {
                running = true;
                try { runningExe = procs[0].MainModule?.FileName; } catch { }
            }
            foreach (var p in procs) p.Dispose();
        }
        catch { }

        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerToys", "PowerToys.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerToys", "PowerToys.exe")
        };
        string? exe = runningExe ?? candidates.FirstOrDefault(File.Exists);
        if (running)
        {
            return new PluginProbeResult(true, true, exe, "运行中 · 已补齐 PDF/MD/SVG 原生预览");
        }
        if (!string.IsNullOrWhiteSpace(exe))
        {
            return new PluginProbeResult(true, false, exe, "已安装 · 系统预览组件已就绪");
        }
        return new PluginProbeResult(false, false, null, "未安装（微软官方预览增强套件）");
    }

    public static bool LaunchPowerToysBackground(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsListaryPresent()
    {
        try
        {
            var procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                try
                {
                    if (p.ProcessName.StartsWith("Listary", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        string[] dirs =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Listary"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Listary"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Listary")
        };
        return dirs.Any(Directory.Exists);
    }

    public static string? FindEverythingExecutable()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "Everything.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Everything", "Everything.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Everything", "Everything.exe"),
            Path.Combine(PluginsRootDir, "Everything", "Everything.exe")
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        // Check standard Windows Uninstall registry entries
        foreach (var (hive, subKey) in new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        })
        {
            try
            {
                using var root = hive.OpenSubKey(subKey, false);
                if (root == null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var item = root.OpenSubKey(name, false);
                    if (item == null) continue;
                    string? dn = item.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(dn) || !dn.Contains("Everything", StringComparison.OrdinalIgnoreCase)) continue;

                    string? loc = item.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(loc))
                    {
                        string p = Path.Combine(loc.Trim('"'), "Everything.exe");
                        if (File.Exists(p)) return p;
                    }
                    string? icon = item.GetValue("DisplayIcon") as string;
                    if (!string.IsNullOrWhiteSpace(icon))
                    {
                        string cleaned = icon.Split(',')[0].Trim('"', ' ');
                        if (cleaned.EndsWith("Everything.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cleaned))
                            return cleaned;
                    }
                }
            }
            catch { }
        }

        return null;
    }

    public static bool LaunchEverythingBackground(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "-startup",
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool LaunchQuickLookBackground(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsWingetAvailable()
    {
        try
        {
            string localWinApps = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(localWinApps)) return true;

            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = "winget",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool Ok, string Message)> InstallOrUpdatePluginAsync(
        string pluginId,
        bool isUpdate,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        var plugin = GetPlugin(pluginId);
        if (plugin == null) return (false, "未找到该插件定义");

        if (!IsWingetAvailable())
        {
            try { Process.Start(new ProcessStartInfo(plugin.OfficialUrl) { UseShellExecute = true }); } catch { }
            return (false, $"当前系统未检测到 winget，已为你打开 {plugin.Name} 官方下载页");
        }

        string action = isUpdate ? "upgrade" : "install";
        string label = isUpdate ? "更新" : "安装";
        onProgress?.Invoke($"正在通过微软官方 winget {label} {plugin.Name}...");

        string args = $"{action} --id {plugin.WingetId} -e --source winget --accept-package-agreements --accept-source-agreements";
        var (exitCode, output) = await RunWingetAsync(args, ct).ConfigureAwait(false);

        // If upgrade says no applicable update, treat as already latest
        if (isUpdate && output.Contains("No applicable upgrade", StringComparison.OrdinalIgnoreCase))
        {
            return (true, $"{plugin.Name} 已是官方最新版本");
        }

        var probeAfter = plugin.Probe();
        if (exitCode == 0 || probeAfter.IsInstalled)
        {
            if (probeAfter.IsInstalled && !probeAfter.IsRunning &&
                !string.IsNullOrWhiteSpace(probeAfter.ExecutablePath) &&
                plugin.TryLaunchBackground != null)
            {
                onProgress?.Invoke($"正在后台静默启动 {plugin.Name}...");
                plugin.TryLaunchBackground(probeAfter.ExecutablePath);
            }
            return (true, $"{plugin.Name} {label}完成！");
        }

        try { Process.Start(new ProcessStartInfo(plugin.OfficialUrl) { UseShellExecute = true }); } catch { }
        return (false, $"{plugin.Name} {label}未完成（code {exitCode}），已打开官网供手动下载");
    }

    public static async Task<(bool Ok, string Message)> UninstallPluginAsync(
        string pluginId,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        var plugin = GetPlugin(pluginId);
        if (plugin == null) return (false, "未找到该插件定义");

        onProgress?.Invoke($"正在停止并卸载 {plugin.Name}...");
        try
        {
            string procName = pluginId.ToLowerInvariant() switch
            {
                "everything" => "Everything",
                "powertoys" => "PowerToys",
                _ => "QuickLook"
            };
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { p.Kill(); p.WaitForExit(1500); } catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        bool removed = false;
        if (IsWingetAvailable())
        {
            var (exitCode, _) = await RunWingetAsync(
                $"uninstall --id {plugin.WingetId} -e --accept-source-agreements", ct).ConfigureAwait(false);
            removed = exitCode == 0;
        }

        string selfDir = Path.Combine(PluginsRootDir, plugin.Name);
        if (Directory.Exists(selfDir))
        {
            try { Directory.Delete(selfDir, recursive: true); removed = true; } catch { }
        }

        var after = plugin.Probe();
        if (!after.IsInstalled || removed)
        {
            return (true, $"已卸载 {plugin.Name}");
        }
        return (false, $"未能自动卸载 {plugin.Name}，请在系统「设置 → 应用」中手动卸载");
    }

    private static async Task<(int ExitCode, string Output)> RunWingetAsync(string args, CancellationToken ct)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "winget.exe",
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            p.Start();
            var stdOutTask = p.StandardOutput.ReadToEndAsync(ct);
            var stdErrTask = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            string text = (await stdOutTask.ConfigureAwait(false)) + "\n" + (await stdErrTask.ConfigureAwait(false));
            return (p.ExitCode, text);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
