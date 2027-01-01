<div align="center">

<img src="Assets/SanqingAltarBanner.jpg" alt="PandaIncense" width="100%" />

# PandaIncense (熊猫烧香)

**Cyber-Taoism × Windows 11 Native Desktop Organizer · 165Hz Edge Drawers · Universal Space Preview · Instant Launcher**

Portable Single-File · Zero Ads & Zero Telemetry · `.NET 10 LTS` · Restores Native Desktop on Exit

[简体中文](README.md) | English · [Changelog](CHANGELOG.md)

[![Release](https://img.shields.io/github/v/release/Wanha1/PandaIncense?color=22d3ee&label=Latest)](https://github.com/Wanha1/PandaIncense/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0ea5e9)](https://github.com/Wanha1/PandaIncense/releases/latest)
[![DotNet](https://img.shields.io/badge/.NET-10.0%20LTS-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
[![License](https://img.shields.io/badge/License-MIT-f5c451)](LICENSE)

</div>

> Note: The application UI is currently in **Simplified Chinese**, designed specifically for Windows 11 power users and Chinese office workflows (Pinyin search, WeChat/WeCom drag-out, WPS compatibility, and Cyber-Taoism visual craft).

---

## Highlights

- **Native Desktop Split Layout (Zero Replacement)**: Keeps Windows' native desktop intact — arranges shortcuts on the left and files on the right with automatic layout snapshots, one-click undo, Fences-style rules, and stale-file archiving.
- **165Hz Auto-Hide Edge Drawers**: Thin 2px cyan-gold edge glow slides out **Recent**, **Downloads / WeCom**, **Desktop**, or custom folder drawers smoothly above active apps. Dragging files out cleanly dodges the drawer with no black DWM backbuffer.
- **Listary-Class Instant Launcher (`Alt + Space` / Optional Double-`Ctrl`)**: Singleton pre-warmed window opens in **< 10ms** with cached Start Menu app icons, Pinyin initials, usage frequency boost, inline math (`=125*38.5`), and free dual-engine full-disk search (Everything IPC → Windows Search Index).
- **Universal `Space` Quick Preview**:
  - Built-in **Edge WebView2** renders **PDF, interactive HTML (no 50KB cap), SVG, and themed Markdown** out of the box on clean Windows 11 PCs.
  - Native Windows `IPreviewHandler` with shimmer loading for **Word / Excel / PowerPoint / CAD**.
  - Zero-bloat built-in engine handles **DOCX (colors, embedded images, merged tables)**, **XLSX (`activeTab`, hidden sheets skipped, dates/percentages)**, **WPS (`.wps/.et/.dps`)**, **Apple iWork (`.pages/.numbers/.key`)**, **XMind**, **CSV/TSV**, **EML**, **HEIC**, and **all mainstream archives (`.zip/.7z/.rar/.tar/.gz/.zst/.iso`)**.
  - **Double-tap `Space`** anywhere (even after reading) to close preview and reveal the file in Explorer; `←/→` flips through sibling files.
- **3-Source Wallpaper Center**: Combines Bing Daily UHD, Windows Insider packs, and custom local folders with automatic dark/light glass adaptation.
- **Lightweight & Safe**: Foreground-aware mouse hook, blur release on hide, atomic config backups, and GitHub Releases hot-update with SHA-256 verification.

---

## Download

Get the latest build from **[GitHub Releases](https://github.com/Wanha1/PandaIncense/releases/latest)**:

| Variant | Asset | Size | Notes |
| :--- | :--- | :--- | :--- |
| **Lightweight (Recommended)** | [`PandaIncense-win-x64.exe`](https://github.com/Wanha1/PandaIncense/releases/latest/download/PandaIncense-win-x64.exe) | ~2.61 MB | Requires `.NET 10 Desktop Runtime` (bundles WebView2 loader cleanly inside the EXE) |
| **Standalone** | [`PandaIncense-win-x64-standalone.exe`](https://github.com/Wanha1/PandaIncense/releases/latest/download/PandaIncense-win-x64-standalone.exe) | ~73 MB | Zero runtime prerequisites; double-click and run |
| **Checksums** | [`SHA256SUMS.txt`](https://github.com/Wanha1/PandaIncense/releases/latest/download/SHA256SUMS.txt) | — | SHA-256 verification hashes |

---

## Build Locally

Requires [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows:

```powershell
# Lightweight single-file EXE (dist\熊猫烧香.exe)
.\publish.ps1

# Standalone zero-dependency single-file EXE
.\publish.ps1 -SelfContained
```

Official release binaries are built publicly via [GitHub Actions](.github/workflows/release.yml).

## License

[MIT License](LICENSE) · Created by **绾海 · wenfeng.xyz**
