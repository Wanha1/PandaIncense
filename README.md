<div align="center">

<img src="Assets/SanqingAltarBanner.jpg" alt="熊猫烧香 (PandaIncense)" width="100%" />

# 熊猫烧香 (PandaIncense)

**赛博道教国潮 × Win11 原生桌面整理 · 165Hz 隐身抽屉 · 全格式空格预览 · Listary 级秒搜启动器**

纯绿色单文件 · 零广告零遥测 · `.NET 10 LTS` · 退出自动还原原生桌面

简体中文 | [English](README.en.md) · [更新日志](CHANGELOG.md)

[![Release](https://img.shields.io/github/v/release/Wanha1/PandaIncense?color=22d3ee&label=最新版本)](https://github.com/Wanha1/PandaIncense/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0ea5e9)](https://github.com/Wanha1/PandaIncense/releases/latest)
[![DotNet](https://img.shields.io/badge/.NET-10.0%20LTS-512BD4)](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)
[![License](https://img.shields.io/badge/License-MIT-f5c451)](LICENSE)

</div>

---

## 核心亮点（10 秒看懂）

| 模块 | 核心能力 |
| :--- | :--- |
| **原生桌面分栏** | 左软件右文件自动归位，**不替换系统桌面**；重排前自动存快照，可随时撤销；支持 Fences 风格分类规则与一键归档陈年文件 |
| **165Hz 隐身抽屉** | 顶边 / 右边 2px 青金微光，悬停滑出「最近打开 / 下载 / 企微 / 自定义目录」；拖出文件自动避让无黑框，直发微信 / 企微 |
| **Listary 级全局秒搜** | `Alt + Space`（可选**双击 `Ctrl`**）**< 10ms 瞬开**；支持**拼音首字母**、高频使用加权、`=算式` 实时速算、开始菜单软件与双引擎全盘搜索（Everything / Win 索引） |
| **全格式空格预览** | 集成系统原生 **Edge WebView2**（裸机免装 PDF/网页/SVG/Markdown）+ 微软 Office 原版排版（流光加载动画）+ 内置增强引擎（Word 红头嵌图 / Excel 还原页签日期百分比 / WPS 兼容 / 苹果 iWork / XMind / CSV / 全压缩包）；**双击空格直接打开文件位置** |
| **融合壁纸中心** | 聚合 Bing 每日 UHD、Windows 官方内测壁纸包与自定义本地目录；按壁纸明暗自动切换玄墨深色 / 宣纸浅色毛玻璃 |
| **纯绿超低占用** | 前台感知鼠标钩子 + 隐藏释放模糊层 + 原子配置备份；待机 CPU < 0.02%，零后台捆绑，删除 exe 即卸载 |

---

## 立即下载

前往 **[GitHub Releases 最新版](https://github.com/Wanha1/PandaIncense/releases/latest)**，或点击下表直接下载：

| 版本 | 文件名（点击直下） | 体积 | 适合人群 |
| :--- | :--- | :--- | :--- |
| **轻量单文件版（推荐）** | [`PandaIncense-win-x64.exe`](https://github.com/Wanha1/PandaIncense/releases/latest/download/PandaIncense-win-x64.exe) | ~2.61 MB | 已装 `.NET 10 Desktop Runtime` 的 Win11 用户（内嵌 WebView2 桥接库，零散落 DLL） |
| **独立免安装单文件版** | [`PandaIncense-win-x64-standalone.exe`](https://github.com/Wanha1/PandaIncense/releases/latest/download/PandaIncense-win-x64-standalone.exe) | ~73 MB | 不想装任何运行库、双击即跑的用户 |
| **校验文件** | [`SHA256SUMS.txt`](https://github.com/Wanha1/PandaIncense/releases/latest/download/SHA256SUMS.txt) | — | 核对安装包 SHA-256 完整性 |

> **3 步上手**：下载 → 双击运行（首次不擅自改壁纸、不打乱桌面）→ 把鼠标移到屏幕最上方青金微光处，或按 `Alt + Space` 开始使用。

### 首次运行提示需要 `.NET Desktop Runtime 10`？
这是微软官方的桌面运行环境（`.NET 10 LTS` 官方支持至 2028 年 11 月），类似玩游戏需要 DirectX，安全无捆绑：
- 在弹窗里点「是」前往微软官网安装；或执行命令：`winget install Microsoft.DotNet.DesktopRuntime.10`
- 不想安装任何运行库，直接下载上方 **独立免安装单文件版**。

---

## 常用快捷键

| 快捷键 | 功能 |
| :--- | :--- |
| `Alt + Space`（或可选双击 `Ctrl`） | 瞬开全局搜索（软件 / 最近 / 桌面 / 下载 / 全盘 / `=算式` 速算） |
| `Space` | 快速预览选中文件（Word / Excel / PPT / PDF / 网页 / 图片 / 脑图 / 压缩包等） |
| `双击 Space` | 关闭预览并立即打开文件所在文件夹（任意阅读时长均可） |
| `←` / `→` | 在预览窗口内连续翻阅上一份 / 下一份文件 |
| `Alt + Enter` | 打开当前选中文件所在文件夹并定位选中 |
| `Alt + ~` | 呼出 / 退回桌面抽屉（置顶悬浮 ↔ 贴壁纸层） |
| `Ctrl + Alt + R` | 一键整理桌面（左软件右文件，自动保存撤销快照） |
| `双击桌面空白处` | 一键清屏隐藏 / 恢复全部桌面图标 |
| `F2` / `Ctrl + C` / `Esc` | 重命名 / 复制文件直贴微信企微 / 清空搜索或关闭窗口 |

---

## 支持预览的文件格式速查

- **免装任何软件（纯裸机开箱即看）**：
  - **文档与网页**：`.pdf`、`.html` / `.htm` / `.mhtml`、`.svg`、`.md` / `.markdown`（系统原生 Edge WebView2 满血渲染，无 50KB 限制）
  - **现代 Office 与模板**：`.docx` / `.dotx` / `.dotm`（红头字色 + 内嵌图片 + 真边框合并表格）、`.xlsx` / `.xlsm` / `.xltx` / `.xltm`（跳过隐藏表 + 定位上次页签 + 日期/百分比格式）、`.pptx` / `.potx` / `.potm`
  - **WPS 专属格式**：`.wps` / `.et` / `.dps`（新版封包支持完整预览 + 一键转副本用 Office 365 打开；老版兼容模式安全提取可读文字）
  - **苹果生态**：`.pages` / `.numbers` / `.key`（内嵌高清预览图）、`.heic` / `.heif` / `.mov`
  - **数据与导图**：`.csv` / `.tsv`（表格视图）、`.xmind`（高清缩略图 / 树状大纲）、`.eml`（邮件头与正文）
  - **全主流压缩包**：`.zip`、`.tar`、`.gz`、`.tgz`、`.7z`、`.rar`、`.bz2`、`.xz`、`.zst`、`.iso`、`.cab`
  - **代码 / 文本 / 音视频 / 文件夹**：50+ 源码与配置后缀（含 ≤512KB 纯文本自动嗅探）、常见图片与音视频、文件夹清单
- **装有对应软件时自动升级 100% 原版排版**：Word / Excel / PPT / CAD (`.dwg` / `.dxf`) 等。

---

## 卸载与数据清理

1. 右键右下角「熊猫烧香」托盘图标 → 点击「退出熊猫烧香」（自动还原原生桌面图标显示）；
2. 删除 `.exe` 文件即可，零残留（若需清除配置、壁纸与缓存，删除 `%LOCALAPPDATA%\DeskWorkbench`）。

---

## 本地编译与参与

需要 [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0) 与 Windows PowerShell：

```powershell
# 轻量单文件版 (dist\熊猫烧香.exe)
.\publish.ps1

# 独立免运行库单文件版
.\publish.ps1 -SelfContained
```

所有正式发布包均由 [GitHub Actions](.github/workflows/release.yml) 公开构建并附带 `SHA256SUMS.txt` 校验。

## 更新日志与开源协议

- 完整版本演进请查看 **[CHANGELOG.md](CHANGELOG.md)**
- 基于 [MIT License](LICENSE) 开源 · 制作：**绾海 · wenfeng.xyz**
