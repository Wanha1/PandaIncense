<div align="center">

<img src="Assets/SanqingAltarBanner.jpg" alt="熊猫烧香 (PandaIncense)" width="100%" />

# 熊猫烧香 (PandaIncense)

**赛博道教国潮 × Win11 原生桌面整理 · 165Hz 隐身抽屉 · 双源融合壁纸工作台**

纯绿色单文件 · 零广告零遥测 · 极低资源占用 · 退出自动还原原生桌面

[![Release](https://img.shields.io/github/v/release/Wanha1/PandaIncense?color=22d3ee&label=最新版本)](https://github.com/Wanha1/PandaIncense/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0ea5e9)](https://github.com/Wanha1/PandaIncense/releases/latest)
[![License](https://img.shields.io/badge/License-MIT-f5c451)](LICENSE)

</div>

> 视觉灵感源自「熊猫烧香祭拜三清」——将道袍熊猫、三柱朱砂香、八卦电路与青玉祥云融入现代 Windows 11 亚克力工作台。

---

## 核心功能全景

### 1. 原生桌面左右分栏（不破坏系统桌面）
- **左软件 · 右文件**：不篡改、不替换 Windows 原生桌面，自动将系统图标及 `.lnk`/`.url` 软件快捷方式排在左侧（↓→），文档/文件夹排在右侧（↓←）。
- **新文件自动归位**：新下载或新建到桌面的文件自动追加到右侧尾部，**不填补删除空位**，完整保留肌肉记忆。
- **一键重排**：按 `Ctrl + Alt + R` 或右键托盘「敬香重排桌面图标」即可紧凑归位；也保留可选的旧版接管模式。

### 2. 165Hz 多抽屉隐身工作台
- **4 种布局模式实时切换**：顶部多窗口并排（推荐）/ 右侧多窗口竖排 / 右侧多窗口双列 / 旧版单窗口模式。
- **顶边 / 侧边 2px 青金微光感应线**：隐藏后在屏幕边缘保留一条极细渐变微光（可在设置中切换为完全隐身），鼠标轻移即以 165Hz 零重分配动画丝滑滑出，且处于桌面层会被最大化/全屏应用自动遮盖。
- **三大默认视图 + 自定义文件夹抽屉**：
  - **最近打开**：聚合系统与 Office Recent，自动过滤系统协议噪声，精准标记「本次修改 / 曾修改 / 仅查看」。
  - **桌面文件**：支持「近 30 天 / 仅文件 / 文件夹」筛选，以及**陈年旧文件一键归档**至 `Desktop\00_历史归档`（绝不动软件图标与活跃文件）。
  - **下载 / 企微缓存**：自动探测本机活跃企业微信缓存账号；**未安装企微的电脑自动切换为通用「下载中心」**（筛选近 7 天 / 仅文件）。
  - **自定义洞天抽屉**：可将任意常用工作目录固定为独立桌面抽屉，支持自由拖拽、磁吸对齐、重命名与位置锁定。

### 3. 高效文件操作与交互
- **多选批拖直发微信 / 企微**：支持 `Ctrl` / `Shift` 多选后直接拖入聊天窗口或桌面，`Ctrl + C` 支持批量文件直贴发送。
- **灵镜快速预览 (`Space`)**：按空格即时预览图片、文本（自动兼容 UTF-8 / GBK 中文防乱码）、文件夹与文件元数据；若本机装有 QuickLook 则自动优先调用。
- **星标置顶**：支持单选/多选星标置顶至工作区，跨标签快速对照处理。

### 4. 双击桌面空白处一键清屏
- 双击桌面任意空白位置即可隐藏/恢复全部桌面图标，赏壁纸更纯粹。
- 内置 `IFolderView` 官方坐标命中检测，**双击图标本身绝不会误触发**。

### 5. 双源融合壁纸中心（可一键彻底关闭）
- **Bing 每日 UHD 壁纸**：按 canonical `OHR` key 自动去重，同步本地 Bing 客户端缓存并保留中文说明。
- **Windows Insider / 微软官方设计壁纸库**：支持按需在线发现并流式下载微软官方壁纸包（自动解压并清理临时 ZIP），也支持直接拖入 ZIP 或图片导入。
- **收藏与管理**：支持「★ 收藏」筛选标签，右键壁纸可设为桌面壁纸、收藏/取消收藏、在资源管理器定位、打开 Windows 锁屏设置或移至回收站。
- **智能护眼主题 & 零冲突避让**：可按壁纸顶部明暗自动切换**玄墨深色（赛博道观） / 宣纸浅色（国潮朱砂）**毛玻璃；检测到官方 Bing 客户端运行时自动避让；在设置关闭壁纸功能后后台彻底零网络、零内存占用。

### 6. 极致低占用与省电架构
- **前台感知鼠标钩子**：通过 `SetWinEventHook` 仅在切到桌面时挂载 `WH_MOUSE_LL`，在浏览器、办公软件与游戏中 **0 鼠标移动唤醒**。
- **单一共享热区探测 + 隐藏释放 DWM 模糊层**：多抽屉共用单个低功耗 `Background` 定时器，收起隐藏时关闭 `WCA` 模糊表面并收紧虚拟化预缓存，自动执行工作集修剪（静置工作集可压低至 ~18–25 MB，CPU < 0.02%）。
- **分域增量监听 + 睡眠/锁屏自愈**：哪个目录变动只刷新对应抽屉，`FileSystemWatcher` 缓冲区扩至 32 KB 并支持溢出自动恢复；锁屏与全屏时暂停动画/探测，合盖睡眠唤醒后自动重建桌面句柄并重锚抽屉。
- **长期常驻防坑**：配置文件原子写入并自动保留 `.bak` 备份防断电损坏；30 天壁纸自动清理永久保护当前在用与「★ 收藏」壁纸；最大化浏览器/文档窗口顶栏不会误触发背后抽屉弹出；日志超 512 KB 自动轮转。

### 7. 绿色安全与 GitHub 在线热更新
- **初次入殿引导**：首次启动绝不擅自换壁纸、绝不擅自打乱桌面图标，开机自启默认不勾选；开启自启后若移动 `.exe` 位置，启动时自动修复注册表路径。
- **在线热更新（含 SHA-256 校验）**：每日静默检测 GitHub Releases 新版本（仅轻气泡提醒，绝不强制安装）；内置 302 跳转兜底防 API 限流，一键流式下载、校验 `SHA256SUMS.txt` 并以 UTF-8 BOM 脚本原子替换重启。
- **零遥测、零路径泄漏**：构建启用 `Deterministic` 与 `PathMap` 脱敏，全部正式包均由 GitHub Actions 公开透明编译。

---

## 下载与安装

前往 **[GitHub Releases 最新版](https://github.com/Wanha1/PandaIncense/releases/latest)** 查看更新说明，或**直接点击下表文件名立即下载**（下载后可随意重命名为 `熊猫烧香.exe`）：

| 版本 | 资产文件名（点击直下） | 体积 | 适合人群 |
| :--- | :--- | :--- | :--- |
| **轻量单文件版（推荐）** | [`PandaIncense-win-x64.exe`](https://github.com/Wanha1/PandaIncense/releases/latest/download/PandaIncense-win-x64.exe) | ~1.5 MB | 绝大多数 Win11 用户（需已安装微软官方 `.NET 8 Desktop Runtime`） |
| **独立零依赖单文件版** | [`PandaIncense-win-x64-standalone.exe`](https://github.com/Wanha1/PandaIncense/releases/latest/download/PandaIncense-win-x64-standalone.exe) | ~68 MB | 不想安装任何运行库、双击即跑的用户 |
| **SHA-256 校验文件** | [`SHA256SUMS.txt`](https://github.com/Wanha1/PandaIncense/releases/latest/download/SHA256SUMS.txt) | — | 核对下载包完整性 |

### 首次运行提示下载「.NET Desktop Runtime 8」？

完全不是病毒或流氓软件！它就像玩大型游戏需要安装 DirectX 一样，是**微软官方**提供的 Windows 桌面运行环境（约 55 MB，只需装一次）。

任选一种最安心的方式即可：
1. 点击系统提示框里的「是」，前往微软官网 `dotnet.microsoft.com` 下载安装 `.NET Desktop Runtime 8.x (x64)`；
2. 或在终端执行一行官方命令：
   ```powershell
   winget install Microsoft.DotNet.DesktopRuntime.8
   ```
3. 或直接下载上表中的 `PandaIncense-win-x64-standalone.exe` 免运行库版。

---

## 常用快捷键

| 操作 / 快捷键 | 功能 |
| :--- | :--- |
| `Alt + ~` | 全部呼出 / 退回桌面抽屉（置顶悬浮 ↔ 贴壁纸层） |
| `Ctrl + Alt + R` | 一键重排桌面（左软件右文件紧凑归位） |
| `双击桌面空白处` | 一键清屏隐藏 / 恢复全部桌面图标 |
| `Ctrl + F` | 聚焦当前抽屉搜索框 |
| `Ctrl + C` | 批量复制选中文件（可直接粘贴发微信/企微） |
| `Space` | 灵镜快速预览选中文件 |
| `Esc` | 清空搜索 / 收起抽屉 / 关闭预览 |

---

## 卸载方式

1. 右键右下角熊猫托盘图标 → 点击「退出熊猫烧香」（会自动还原桌面图标显示）；
2. 直接删除单个 `.exe` 文件即可，零残留（若开启过开机自启，退出前取消勾选即可）；
3. 如需连配置与缓存壁纸一并清理，删除 `%LOCALAPPDATA%\DeskWorkbench` 文件夹。

---

## 本地编译与打包

需要 [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 与 Windows PowerShell：

```powershell
# 打出轻量单文件版 (dist\熊猫烧香.exe)
.\publish.ps1

# 打出免运行库独立单文件版
.\publish.ps1 -SelfContained
```

所有正式 Release 构建均由 [GitHub Actions](.github/workflows/release.yml) 自动编译生成并附带 `SHA256SUMS.txt` 校验文件。

---

## 开源协议

基于 [MIT License](LICENSE) 开源。制作：**绾海 · wenfeng.xyz**
