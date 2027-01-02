# 更新日志 (Changelog)

本项目遵循语义化版本规范，所有正式安装包均由 [GitHub Actions](.github/workflows/release.yml) 公开构建并附带 `SHA256SUMS.txt`。

---

## v3.14.0-rc2 *(Pre-release 验收版)* — 100% 原格式优先 · Office COM 预热池提速 6~8× · 92MB 大文件流式防卡死 (2027-01-02)
> 面向“既要 100% 原格式、又要足够快”的商业级打磨版（仍标记 `Pre-release`，不影响 `v3.13.0` 正式版用户自动更新）。通过 **41/41** 项全功能测试（含真实桌面 92 MB Word / 45 MB 加密 PPT / 38 MB PDF / 12 MB 图文 PPT / 3.7 MB Excel 双轨压测）。

- **100% 原格式优先 + `ShellPreviewAnchorPool` 后台 STA 预热池**：默认 `PreferFastOfficePreview = false`（`ConfigSchemaVersion = 3142`）；专用后台 STA 线程维护未打开任何文件的轻量 COM Anchor（0 文件锁、90 秒闲置自动释放、退出干净清理），将 Excel 暖开提速至 **`228 ms`（8.2×）**、PPT 提速至 **`212 ms`（6.0×）**、9.2 MB Word **`264 ms`**；全部 Office 扩展名直走 `IInitializeWithFile`，减少无效重试；COM 拒收异常文件自动无感切入内置视图。
- **真实超大文件流式零安装兜底升级**：
  - Excel 改用流式 `XmlReader`（读满 120 行即停，3.7 MB 报表解析仅 **`106 ms`**）；
  - Word 改为后台线程流式 `ParseWordPreviewModel`（92.2 MB `.docx` 解析仅 **`346 ms`**，0 UI 冻结）；
  - PowerPoint 升级为**图文混排内置引擎**（提取封面 + 前 30 页 + 最多 18 张高清配图，12.3 MB 培训 PPT 仅 **`167 ms`**）；
  - 修复 `XNode.ReadFrom(reader)` 推进游标导致的偶数行/段落跳过隐患。
- **全 8 窗与核心服务商业级验收**：新增 `FullFeatureWindowAcceptanceTests`，覆盖 `AboutWindow` / `OnboardingWindow` / `RulesManagerWindow` / `LeftAppsWindow` 深浅主题真实布局与核心服务健康检查，以及桌面真实大文件双轨实测；40 轮压测稳守 **`GDI=0 / USER=0 / Threads=0 / Private=+8.9 MB`**。

## v3.14.0-rc1 *(Pre-release 验收版)* — 零安装真秒开回归 · 商业级质量门禁 · 内存与搜索极致提速 (2027-01-02)
> 商业化发布流程的首个候选验收版（标记 `Pre-release`，不会打扰现有 `v3.13.0` 正式版用户自动更新）。通过实机/沙盒验收后转正发布 `v3.14.0` 养老封板版。

- **回归「零安装看冷门格式」初心**：移除预览降级卡上的 QuickLook / PowerToys 推销按钮（仅保留于设置→插件中心供自选）；新增 **`.rtf`**（免写字板/Word）与 **`.odt / .ods / .odp`**（免 LibreOffice）零依赖原生预览。
- **macOS 级单例热复用预览窗**：`QuickPreviewWindow` 改为热复用并彻底清理大对象引用（40 轮压测私有内存增量从 `+67.0 MB` 降至 **`+6.8 MB`**，GDI/USER/线程增量均为 `0`）；根治 WebView2 3× `about:blank` 导航风暴与 `NavigationId` 串台（暖开提速至 `pdf 40ms` / `html 120KB 43ms` / `md 45ms` / `svg 37ms`）；闲置 90 秒自动回收 Chromium 后台进程。
- **恢复 Word / Excel 真秒开与零闪烁**：默认启用极速内置引擎（`xlsx` 从 `1,038ms` 降至 **`47ms`**，`docx` 从 `155ms` 降至 **`82ms`**），右上角可一键切「原版排版」并持久化记忆；新增 **120ms 延迟加载指示器**与小图/短文同步快路径，快文件零闪烁直接弹出。
- **Windows 全盘搜索最高 292× 提速**：改为 `CONTAINS` 倒排全文索引优先 + `CommandTimeout=2s` + 有界 `LIKE` 兜底（实测 `'2027'` 从 `14,625ms` 降至 **`50ms`**，`'西河'` 从 `672ms` 降至 **`11ms`**）。
- **全局搜索热唤起提速**：`QuickSearchWindow.ShowAndFocus()` 去重刷新与定位调用，从 `72.5ms` 降至 **`27.8ms`**（含渲染 `31.2ms`）。
- **脏文件友好兜底 & 并发/跨语言稳定性**：识别加密 OLE2（`OLE2_ENCRYPTED`）提示密码保护、识别 ERP HTML 伪装 `.xls/.xlsx` 直渲美观表格（防下载弹窗）、友好提示 0 字节空文件；修复 `IconHelper` 高并发 Shell COM 竞态与误缓存 `null` 问题；修复英文/海外版 Windows 下 GBK 编码 `.csv`/`.txt` 乱码（显式尝试 `936`/`54936` 再回退 `CP_ACP`，零额外依赖）；`ShellPreviewHost` 延后 `SW_SHOW` 防止空白 Win32 句柄遮挡加载层；支持 `v3.14.0-rc1` 自动检测升级至未来 `v3.14.0` 正式版。
- **商业级自动化测试门禁**：新增 `DeskWorkbench.Tests`（**37/37 全绿**：31 项 CI 无头门禁 + 6 项 `FlaUI.UIA3` / 动画 / Z-Order / 主题边界 / 40 轮压测），`.github/workflows/release.yml` 强制门禁且对含 `-` 的 tag 自动标记 `--prerelease`。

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
