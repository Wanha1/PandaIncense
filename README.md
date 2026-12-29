<div align="center">

<img src="Assets/SanqingAltarBanner.jpg" alt="熊猫烧香 · 赛博三清" width="100%" />

# 熊猫烧香 (PandaSanqing)

**赛博道教国潮 × Win11 原生桌面整理 · 165Hz 隐身抽屉 · 融合壁纸工作台**

纯绿色本地单文件 · 零广告零遥测 · 退出自动还原原生桌面

[![Release](https://img.shields.io/github/v/release/Wanha1/PandaSanqing?color=22d3ee&label=最新版本)](https://github.com/Wanha1/PandaSanqing/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0ea5e9)](https://github.com/Wanha1/PandaSanqing/releases/latest)
[![License](https://img.shields.io/badge/License-MIT-f5c451)](LICENSE)

</div>

---

## 核心特性

- **赛博道教 / 国潮插画主题**：原创「熊猫烧香祭拜三清」多分辨率图标、三清殿主视觉横幅、玄墨深色 / 宣纸朱砂双主题自适应毛玻璃，托盘动态呼吸烧香微动效。
- **玉清 · 原生桌面左右分栏**：不篡改、不替换系统桌面，左侧自动排软件图标（↓→），右侧自动排文件/文件夹（↓←），新下载/新建文件自动归位到所属侧尾部，不打乱已有肌肉记忆。
- **上清 · 165Hz 隐身抽屉**：顶边/侧边保留 `2px` 青金微光感应线（可在设置切换为完全隐身），鼠标轻移即滑出「最近打开」「下载中心 / 企微缓存」「自定义文件夹」抽屉，支持多选直接拖拽发微信/企微。
- **太清 · 双源融合壁纸仙境**：内置 Bing 每日 UHD 自动去重 + Windows Insider 官方内测/设计壁纸包按需下载，支持「★ 收藏」、右键定位/设为锁屏/移至回收站，以及按壁纸明暗自动切换深/浅主题。
- **双击桌面空白处一键清屏**：双击桌面任意空白位置即可隐藏/恢复全部桌面图标，赏壁纸更纯粹；双击图标本身不会误触发。
- **极致轻量与省电**：前台感知鼠标钩子（其他软件与游戏里 0 鼠标移动唤醒）、单共享低功耗热区探测、隐藏抽屉释放 DWM 模糊层、自动工作集修剪。实测闲置工作集可压低至 ~20 MB，CPU < 0.02%。
- **在线热更新（含 SHA-256 校验）**：支持每日静默检测 GitHub Releases 新版本，托盘/三清殿一键在线下载、校验并原子替换重启，零 API 限流兜底。

---

## 下载与使用

前往 **[GitHub Releases 最新版](https://github.com/Wanha1/PandaSanqing/releases/latest)** 下载：

| 版本 | 文件名 | 体积 | 适合人群 |
| :--- | :--- | :--- | :--- |
| **轻量单文件版（推荐）** | `熊猫烧香.exe` | ~1.5 MB | 绝大多数 Win11 用户（需已安装微软官方 `.NET 8 Desktop Runtime`） |
| **独立零依赖单文件版** | `PandaSanqing-win-x64-standalone.exe` | ~68 MB | 不想安装任何运行库、双击即跑的朋友 |

### 第一次运行提示下载「.NET Desktop Runtime 8」怎么办？

完全不是病毒或流氓软件！它就像玩大型游戏需要安装 DirectX 一样，是**微软官方**提供的 Windows 桌面运行环境（约 55 MB，只需安装一次）。

任选一种最安心的方式即可：
1. 点击系统弹窗里的「是」，前往微软官方 `dotnet.microsoft.com` 下载安装 `.NET Desktop Runtime 8.x (x64)`；
2. 或打开终端执行一行官方命令：
   ```powershell
   winget install Microsoft.DotNet.DesktopRuntime.8
   ```
3. 或直接下载上表中的 `PandaSanqing-win-x64-standalone.exe` 免运行库版。

> **新人友好承诺**：首次启动绝不擅自换掉你的壁纸，也绝不擅自打乱你原本的桌面图标，会弹出「初次入殿 · 三清引导」由你决定。

---

## 常用快捷键

| 操作 / 快捷键 | 功能 |
| :--- | :--- |
| `Alt + ~` | 全部呼出 / 退回桌面抽屉（置顶悬浮 ↔ 贴壁纸层） |
| `Ctrl + Alt + R` | 一键三清归位（左软件右文件紧凑重排） |
| `双击桌面空白处` | 一键清屏隐藏 / 恢复全部桌面图标 |
| `Ctrl + F` | 聚焦当前抽屉搜索框 |
| `Space` | 灵镜快速预览选中文件（图片 / UTF-8 & GBK 文本 / 元数据） |
| `Esc` | 清空搜索 / 收起抽屉 / 关闭预览 |

---

## 卸载方式

1. 右键右下角熊猫托盘图标 → 点击「退出熊猫烧香」（会自动还原桌面图标显示）；
2. 直接删除单个 `.exe` 文件即可，零注册表残留（若开启过开机自启，退出前取消勾选即可）。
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
