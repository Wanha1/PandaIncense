# 更新日志 (Changelog)

本项目遵循语义化版本规范，所有正式安装包均由 [GitHub Actions](.github/workflows/release.yml) 公开构建并附带 `SHA256SUMS.txt`。

---

## v3.13.0 — 丝滑手感与防卡顿死机根治 · GitHub 门面焕新 (2027-01-02)
- **根治悬停抽屉层级 BUG**：修复从顶边呼出「最近打开」等抽屉时偶发卡在浏览器/软件下层的问题（同步双 `IsPeeking` 状态、`SWP_NOOWNERZORDER | SWP_FRAMECHANGED` 强制置顶并在滑入首尾帧二次巩固）。
- **Listary 级全局搜索（< 10ms 瞬开）**：`QuickSearchWindow` 改为单例预热复用（不再每次销毁重建窗口），开始菜单应用与图标改为后台静默缓存，补齐高频打开频次加权。
- **修复 `ShellPreviewHost` 崩溃（`error.log` 实锤）**：将 COM 预览器创建从 `BuildWindowCore` 延后到 `DispatcherPriority.Background`，彻底消除 `InvalidOperationException: 调度程序处理已暂停，但仍在处理消息`。
- **统一流光加载动画 & 防卡顿加固**：首次预览加载移至 `Window_Loaded` 确保首帧流畅呈现彩条；图片 / iWork / XMind 解码与大文件拖入复制全部异步化；补充 `UnobservedTaskException`、日志线程锁与图标缓存扩容（240 → 512）。
- **浅色主题预览按钮精修 & GitHub 门面焕新**：主按钮改用柔和青蓝并补齐次按钮描边；重写 `README.md`，新增英文版 `README.en.md` 与本更新日志 `CHANGELOG.md`。

## v3.12.0 — WebView2 全格式制霸 & 小白体验打磨 (2027-01-01)
- 接入系统原生 **Edge WebView2**（`IncludeNativeLibrariesForSelfExtract` 内嵌桥接库，零散落 DLL），彻底修复 `.html`/`.htm` 50KB 报错，并实现纯裸机 Win11 满血预览 PDF / HTML / SVG / Markdown（含键盘消息桥接）。
- 新增 `.csv`/`.tsv` 表格视图、`.dotx`/`.dotm`/`.xltx`/`.xltm`/`.potx`/`.potm` Office 模板、`.xmind` 缩略图/树状大纲、`.eml` 邮件速览。
- 修复原版预览流光动画过早隐藏 BUG；新装默认 `PreferBuiltInPreview = true`；清理界面技术术语；升级新手引导页并延长首次欢迎抽屉停留至 5.5s。

## v3.11.0 — 方案 A 原版直出预览 & Listary 习惯补齐 (2027-01-01)
- Office/PDF/CAD 默认直接进原版排版并配青金流光进度条（告别中途黑底闪白纸）。
- 升级内置引擎：Word 支持红头字色/对齐/内嵌图片与底色表格；Excel 跳过隐藏表、默认定位 `activeTab`、还原日期/百分比/千分位格式；WPS（`.wps/.et/.dps`）支持魔数嗅探 + 一键转副本用 Office 打开 / 兼容文字速览。
- 新增苹果系（`.heic`/`.heif`/`.pages`/`.numbers`/`.key`）与全主流压缩包（`.7z`/`.rar`/`.tar`/`.gz`/`.zst`/`.iso` 等）预览。
- 全局搜索新增可选**双击 `Ctrl`** 呼出、完整 `Space` 预览联动、`=算式` 实时计算与 `→` 快捷动作菜单；插件中心新增微软官方 **PowerToys** 并支持只读检测 Win 增强索引。

## v3.10.0 – v3.10.1 — 预览交互与拖出避让重塑 (2027-01-01)
- 修复高 DPI 下 `ShellPreviewHost` 错位白块遮挡标题栏问题。
- 实现全场景「双击空格」零延迟打开文件位置与 `←/→` 连续翻阅同步高亮。
- 拖出文件时抽屉改为直接移出屏幕边缘避让，彻底消除半透变黑框问题。
- 新增 GB2312 拼音首字母搜索、热复用 `Windows Search` 索引连接与打开频次学习。

## v3.9.0 – v3.9.3 — 三层万能搜与插件中心 (2027-01-01)
- 抽屉搜框升级「本抽屉 → 全抽屉 → 全盘」三层自动渐进搜索。
- 新增可扩展效率插件中心（按需通过官方 `winget` 安装/更新/卸载 Everything 与 QuickLook）。
- 统一 `PreviewKeyDown` 修复空格被列表/输入框吞掉问题，修复搜索后抽屉无法自动隐藏、悬停顶层置顶与 `SystemIndex` 重复路径/大小问题。

## v3.8.0 – v3.8.1 — .NET 10 LTS 养老版与自由缩放 (2026-12-30 – 2027-01-01)
- 升级至 `.NET 10 LTS`（官方支持至 2028 年 11 月）。
- 新增免费双引擎全盘搜索（Everything IPC + Windows 原生 `SystemIndex`）与开始菜单应用搜索。
- 壁纸中心、设置与关于窗口支持无边框拖动与多向自由缩放，全面焕新关于页诊断卡片。

## v3.6.0 – v3.7.2 — 开源热更新、规则引擎与国潮图标 (2026-12-29 – 2026-12-30)
- 上线 GitHub Actions 自动构建发布与 SHA-256 校验热更新，MIT 协议开源。
- 新增 Fences 风格桌面自动分类规则引擎、桌面布局快照撤销、抽屉缩略图网格视图与 `F2` 原地重命名。
- 换装高辨识度暖金宣纸国潮熊猫烧香统一图标与动态托盘香火微动效。
