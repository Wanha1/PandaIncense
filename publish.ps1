param(
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "DeskWorkbench.csproj"
$distDir = Join-Path $root "dist"
$appDir = Join-Path $root "app"
$stageDir = Join-Path $root "obj\publish_singlefile"

Write-Host "=== 熊猫烧香 (PandaIncense) 单文件打包脚本 ===" -ForegroundColor Cyan

# 1. Gracefully exit any running instance before updating app\ or dist\
$running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -in @("DeskWorkbench", "熊猫烧香") }
if ($running) {
    Write-Host "检测到运行中实例，正在发送优雅退出指令..." -ForegroundColor Yellow
    $firstPath = ($running | Select-Object -First 1).Path
    if ($firstPath -and (Test-Path $firstPath)) {
        try { & $firstPath --exit | Out-Null } catch {}
    }
    Start-Sleep -Milliseconds 1200
    $still = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -in @("DeskWorkbench", "熊猫烧香") }
    if ($still) {
        $still | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 500
    }
}

# 2. Clean staging & dist folders
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

# 3. Build regular Release (keeps app\ fresh as well)
Write-Host "[1/4] 编译 Release..." -ForegroundColor Green
dotnet build $proj -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "Release 编译失败" }

$relBin = Join-Path $root "bin\Release\net10.0-windows"
if (-not (Test-Path $appDir)) { New-Item -ItemType Directory -Path $appDir -Force | Out-Null }
Copy-Item -Path (Join-Path $relBin "*") -Destination $appDir -Recurse -Force

# 4. Publish single-file EXE (default: lightweight framework-dependent ~1.2-1.5 MB)
$scFlag = if ($SelfContained) { "true" } else { "false" }
$modeLabel = if ($SelfContained) { "独立零依赖单文件版" } else { "轻量单文件版 (依赖微软官方 .NET 10 Desktop Runtime)" }
Write-Host "[2/4] 发布 $modeLabel ..." -ForegroundColor Green

$pubArgs = @(
    "publish", $proj,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", $scFlag,
    "-o", $stageDir,
    "-p:PublishSingleFile=true",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "--nologo"
)
if ($SelfContained) {
    $pubArgs += "-p:EnableCompressionInSingleFile=true"
    $pubArgs += "-p:IncludeNativeLibrariesForSelfExtract=true"
}

& dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw "单文件发布失败" }

$publishedExe = Join-Path $stageDir "DeskWorkbench.exe"
$distExe = Join-Path $distDir "熊猫烧香.exe"
Copy-Item -Path $publishedExe -Destination $distExe -Force

# 5. Generate friend-friendly plain-language guide & official .NET 10 helper script
Write-Host "[3/4] 生成发给朋友的说明文档与运行库自检脚本..." -ForegroundColor Green

$readmePath = Join-Path $distDir "发给朋友的使用说明.txt"
$readmeContent = @"
======================================================
  熊猫烧香（赛博三清 · Win11 桌面整理与融合壁纸工作台）
======================================================

一、这是什么？
  一款纯绿色、零广告、零遥测的 Win11 轻量桌面小工具：
  1. 屏幕最顶边有 2px 青金微光感应线，鼠标移过去自动滑出「最近打开」「下载」抽屉，支持多选直接拖拽发微信 / 企微；
  2. 按 Alt + Space 随时呼出全局搜索，一键查找桌面/开始菜单软件、最近打开、桌面、下载与企微文件，并自动联动 Everything / Windows 系统索引免费搜全盘；
  3. 双击桌面任意空白处，一键清屏隐藏/恢复所有桌面图标，赏壁纸更纯粹；
  4. 右下角「熊猫烧香」托盘图标，右键可一键整理桌面（重排前自动存快照，可随时撤销）、切换三源壁纸与自动分类规则；
  5. 首次打开不会擅自换掉你的壁纸，也不会擅自打乱你的桌面图标，一切由你选择。

二、双击运行如果弹窗提示下载「.NET Desktop Runtime 10」怎么办？
  请放心，这完全不是病毒或流氓软件！
  它就像玩大型游戏需要安装 DirectX 一样，是【微软官方】提供的 Windows 桌面运行环境（仅约 55 MB，装一次以后所有新版 Windows 工具都能用）。

  你可以任选以下最安心的一种方式安装：
  【方式 A：官方弹窗直接点】
    点击系统提示框里的「是」，浏览器会自动跳转到微软官方网站 dotnet.microsoft.com，下载并安装「.NET Desktop Runtime 10.x (x64)」即可。

  【方式 B：用同目录小白自检脚本】
    双击「环境自检与官方运行库安装（小白点我）.cmd」，它会自动检测是否已安装，并提供「一键微软官方源 winget 安装」或「直达微软官网下载页」。

  【方式 C：一行命令安装（极客推荐）】
    打开 Windows 终端 / PowerShell，粘贴回车即可：
      winget install Microsoft.DotNet.DesktopRuntime.10

  【免折腾提示】
    如果你或朋友依然不想装任何运行库，也可让作者运行 publish.ps1 -SelfContained 生成自带运行库的独立单文件版。

三、如何在线更新？
  本软件已开源至 GitHub（https://github.com/Wanha1/PandaIncense/releases）：
  - 启动后每日静默检测一次新版本，有更新仅在右下角轻气泡提醒（不自动安装）；
  - 右键右下角熊猫图标 -> 「检查更新」或打开「三清殿」，点击「立即更新」即可自动下载、校验 SHA-256 并热更新重启。

四、怎么卸载？
  1. 右键右下角熊猫图标 -> 点击「退出熊猫烧香」（会自动还原桌面图标显示）；
  2. 直接删除「熊猫烧香.exe」这一个文件即可，零残留。
  （如需连配置与缓存壁纸一起清除，可删除 %LOCALAPPDATA%\DeskWorkbench 文件夹。）
"@
[System.IO.File]::WriteAllText($readmePath, $readmeContent, (New-Object System.Text.UTF8Encoding($false)))

$helperPath = Join-Path $distDir "环境自检与官方运行库安装（小白点我）.cmd"
$helperContent = @"
@echo off
chcp 65001 >nul
title 熊猫烧香 · 环境自检与微软官方运行库引导
color 0B
echo.
echo ====================================================================
echo   熊猫烧香 · 环境自检与微软官方 .NET 10 桌面运行库引导
echo ====================================================================
echo.
echo [说明] 本软件为轻量绿色单文件版，运行需要微软官方提供的
echo        ".NET Desktop Runtime 10.0 (x64)"，类似玩游戏需要的 DirectX，
echo        100%% 来自微软官网，安全无捆绑，只需安装一次即可。
echo.

where dotnet >nul 2>nul
if %errorlevel%==0 (
    dotnet --list-runtimes | findstr /R /C:"Microsoft\.WindowsDesktop\.App 10\." >nul 2>nul
    if %errorlevel%==0 (
        echo [检查结果] 恭喜！你的电脑已安装 .NET 10 桌面运行库！
        echo 正在为你启动「熊猫烧香.exe」...
        start "" "%~dp0熊猫烧香.exe"
        timeout /t 2 >nul
        exit /b 0
    )
)

echo [检查结果] 尚未检测到 Microsoft .NET 10 Desktop Runtime (x64)。
echo.
echo 请选择安装方式：
echo   [1] 使用 Windows 自带 winget 从微软官方源一键安装（推荐）
echo   [2] 打开微软官方下载页面 (https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)
echo   [3] 暂不安装，退出
echo.
set /p choice=请输入数字 1 / 2 / 3 后按回车：

if "%choice%"=="1" (
    echo.
    echo 正在调用微软官方 winget 安装 Microsoft.DotNet.DesktopRuntime.10 ...
    winget install --id Microsoft.DotNet.DesktopRuntime.10 -e --source winget
    echo.
    if %errorlevel%==0 (
        echo [完成] 安装成功！正在为你启动「熊猫烧香.exe」...
        start "" "%~dp0熊猫烧香.exe"
    ) else (
        echo [提示] winget 安装未完成，将为你打开微软官方下载页进行手动安装...
        start "" "https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0"
    )
    pause
    exit /b 0
)

if "%choice%"=="2" (
    echo.
    echo 正在打开微软官网，请找到 ".NET Desktop Runtime 10.x" 并点击 "x64" 下载安装。
    start "" "https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0"
    pause
    exit /b 0
)

echo 已取消。
timeout /t 2 >nul
exit /b 0
"@
[System.IO.File]::WriteAllText($helperPath, $helperContent, (New-Object System.Text.UTF8Encoding($false)))

# 6. Refresh Windows Explorer icon cache so updated PandaSanqing.ico displays immediately
Write-Host "[4/4] 刷新 Windows 图标缓存..." -ForegroundColor Green
try {
    Add-Type -Namespace Win32 -Name ShellRefresh -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int wEventId, int uFlags, System.IntPtr dwItem1, System.IntPtr dwItem2);
"@ -ErrorAction SilentlyContinue
    [Win32.ShellRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
} catch {}

Write-Host ""
Write-Host "打包完成！产物位于：$distDir" -ForegroundColor Cyan
Get-ChildItem $distDir | Select-Object Name, @{Name="SizeMB";Expression={[math]::Round($_.Length / 1MB, 2)}}, Length, LastWriteTime | Format-Table -AutoSize
