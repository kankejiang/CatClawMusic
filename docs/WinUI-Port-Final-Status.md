# CatClawMusic Windows 移植 · 最终状态（一页式）

> **定格时间**：2026-11-30（收尾轮 task-44）
> **一句话结论**：Windows 原生移植（C# / .NET 11 / WinUI 3）已完成 M0–M4.15；Core 规则与 Data 服务基本对齐，UI 主流程可用；四层 246 个 Android 文件**有效覆盖 86.2%**（已移植 181 + 已替代 31），未移植实质仅剩 3 项且均已明确结论；构建 0 警告 0 错误，测试 **1203/1203** 全绿。

## 1. 定格证据（2026-11-30 实测）

| 项 | 结果 |
| --- | --- |
| 构建 | `dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true` → **0 警告 0 错误** |
| 测试 | `dotnet test CatClawMusic.Tests -c Debug` → **1203 通过 / 0 失败 / 总计 1203**（18s） |
| 代码规模 | Core 118 文件 / 12,773 行 · Data 90 / 17,726 · WinUI 86（62 cs + 24 xaml）/ 20,993 · Tests 77 / 18,042 · **合计 371 文件 / 69,534 行**（排除 bin/obj） |
| 工程 | 4 工程：`CatClawMusic.Core`（net11.0）、`CatClawMusic.Data`、`CatClawMusic.WinUI`、`CatClawMusic.Tests`（后三者 net11.0-windows） |
| 并行状态 | 冻结时另有两个 agent 在改 WinUI/Data；构建与测试均已复跑确认稳定（瞬时失败已排除） |

复核命令：

```powershell
dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true
dotnet test CatClawMusic.Tests -c Debug
```

## 2. 覆盖率总表（四层 246 文件，审计 v2 定格）

| 层 | 文件数 | 已移植 | 已替代 | 部分 | 未移植 | 平台专属 | 有效覆盖（已移植+已替代） |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| core | 83 | 67 | 0 | 9 | 2 | 5 | 80.7% |
| lyrico | 48 | 32 | 7 | 7 | 2 | 0 | 81.3% |
| lyrico-audiotag | 14 | 0 | 12 | 0 | 0 | 2 | 85.7% |
| app | 101 | 82 | 12 | 0 | 3 | 4 | 93.1% |
| **合计** | **246** | **181（73.6%）** | **31（12.6%）** | **16（6.5%）** | **7（2.8%）** | **11（4.5%）** | **86.2%** |

data 层（功能聚合口径，47 行，不计入文件总数）：已移植 32、已替代 1、部分 8、未移植 3、平台专属 3。

> 口径：`已移植` = 等价实现/规则已覆盖；`已替代` = 由等价技术栈整体替代（如 TagLibSharp、Jint、XAML/Effects）；`部分` = 核心已覆盖但仍有平台侧缺口或口径落后；`平台专属` = Android 运行时机制/宿主，桌面端按设计不搬。逐文件明细见 `docs/WinUI-Port-Coverage-Audit.md` 第 2/3/8/9/10 节。

## 3. 未移植与平台专属（最终结论）

### 3.1 实质剩余未移植：3 项

| # | 项 | 原因 | 结论 / 现状 |
| --- | --- | --- | --- |
| 1 | `core/ai/MusicSourceRegistry.kt` + 配套 `OkHttpSourceHttp` / `PrefsSourceStorage` | 逆向抓取酷我/网易 eapi 播放链接（AES 签名、GBK 页面），上游随时改版；Windows 已有网易云官方接口与 WebDAV/SMB/CatClaw Server 远程源 | ❌ 不建议补（维护成本/法律风险）；功能已被替代 |
| 2 | `core/audio/AudioCache.kt` 流式缓存服务（含 `CacheSettings`） | 桌面远程曲走整首下载 + Range 读标签，未做边下边播；规则 `AudioCacheRules` 已就绪、LRU/上限已接 `RemoteCacheManager` | ✅ 值得补但非阻塞（体验增强）；决策见 `WinUI-Port-Wiring-TODO.md` W4 |
| 3 | `lyrico/runtime/LyricoEngineSmoke.kt` | Android 开发期 JS 引擎自检工具 | ❌ 不值得补（无用户价值） |

> 审计 v2 的「未移植 7 项」中另有 4 项已在后续轮次落地：许可页覆盖 `ThirdPartyNotices`/`OpenSourceLicensesScreen`、歌曲分享覆盖 `SongShare`、视频导出 MVP 覆盖 `LyricVideoExporter`。

### 3.2 平台专属不建议移植：11 个文件 / 6 个领域

| 领域 | Android 文件 | Windows 对应做法 |
| --- | --- | --- |
| 浏览器/WebView 宿主 | `BrowserNavigator`、`BrowserPreview`、`WebViewBrowserNavigator`、`AgentBrowserPreview` | 系统浏览器打开链接 + `WebPageFetcher` 静态正文（不执行 JS） |
| 媒体库/权限 | MediaStore/SAF 扫描分支、`data/permission/*`（2） | 文件系统扫描 + 文件夹选择器 |
| 通知/后台播放 | `data/service/*`（MediaPlaybackService/PlaybackSessionStarter/NotificationIcons） | SMTC（`SystemMediaControlsService`）+ 进程内 WASAPI 播放 |
| 平台定时器/数据源 | `PositionTicker`、`RemoteAuthDataSources` | `DispatcherQueueTimer` + HTTP/UNC 取流 |
| 主题/壁纸取色 | `CatClawTheme`、`AppearanceSettings.wallpaperHues` | XAML 资源字典 + `Effects/LiquidGlassScene` + DWM |
| 原生解码/标签底层 | `FfmpegFlacDecoder`、`lyrico-audiotag` 的 `FdUtils`/instrumentation test | MediaFoundation/NAudio 解码 + TagLibSharp 标签 |

## 4. 明确不移植项及理由（含"已替代"）

| 项 | 理由 | 桌面做法 |
| --- | --- | --- |
| 手写标签解析器（Id3v2/FlacOgg/Vorbis/Mp4/Apev2/TagBytes/AudioTagLyrics） | 工作量与正确性都劣于成熟库 | TagLibSharp 2.3（LGPL-2.1）整体替代 |
| JS 引擎自研（QuickJS/LyricoScriptHost） | 桌面已有 Node.js 运行时与进程隔离 | `JsPluginRunner` + Node 18+（缺失时降级并给出原因） |
| ReplayGain | Android 自身也跳过（需 ffmpeg + ebur128） | 与 Android 同结论：不实现 |
| 内置 FFmpeg 软解 / FLAC 扩展解码 | MediaFoundation + NAudio 已覆盖本地格式 | 平台解码器 |
| MediaStore/SAF 媒体库索引 | Android API | 文件系统 + SQLite 索引 |
| 前台服务/通知/悬浮窗权限 | Android 运行时机制 | SMTC + 置顶窗口 + 点击穿透 Win32 样式 |
| 壁纸取色（Monet 动态取色） | 平台 API；桌面无等价壁纸语义 | 封面取色 + XAML 主题 |
| 用户可编辑 Yuki 词库（Android `SqliteWordSource` 已移植 SQLite 源） | 桌面已接 `SqliteWordSource`，用户词库 UI 未排期 | 词库源已就绪，UI 可后续加 |
| 宽/窄侧车规则合并（`RemoteSourceRules` ↔ `SidecarRules`） | 语义不同（远程入库 vs Android 镜像），合并会改行为 | 有意双轨，注释已写明 |
| 三个远程缓存命名统一 | 旧缓存路径已落盘，改名会让用户缓存全部失效 | 保持旧哈希；新缓存再按 `AudioCacheRules` |

## 5. 剩余建议与风险

### 5.1 收尾轮后仍开放的事项（按优先级）

| 优先级 | 事项 | 状态 | 风险/说明 |
| --- | --- | --- | --- |
| 高 | W1 歌词空行过滤 | **已接线**（task-42：播放页/全屏歌词实时生效） | `SongDetailViewModel` 仍有内联过滤，属可选收敛 |
| 高 | W2 歌词视频导出 | **MVP 已实现**（Core 规则 + WinUI 服务 + 歌曲工具入口） | 播放页 `OnShareVideo` 仍引导录屏；竖屏单曲 MVP，未做多比例/多段 |
| 中 | W3 播放队列持久化 | **已接线** | 启动恢复（暂停态）/队列与模式变化落盘/退出 Flush；不保存播放进度 |
| 中 | W4 音频缓存剩余成员/流式缓存 | 未接线（规则已交） | 需产品决策；不做则建议删除预留成员 |
| 中 | W5 `EditFieldVisibility` 5 个字段无数据列 | 部分接线 | UI 开关可见但无输入框，建议补列或隐藏 |
| 低 | W6 `InvalidateScanCache`、W7 主题规则归档、W8 SidecarRules 注释 | 未接线/低价值 | 收益有限，见 Wiring-TODO |
| 低 | 批量操作 4/7（封面/元数据匹配已落地） | 已完成 7/7（M4.7 补封面/元数据；ReplayGain 明确跳过） | 与 Android 一致 |

### 5.2 已知限制与风险（不影响当前构建/测试）

- **MVVM 第一道闸门**：`tools/mvvm-check.ps1` 需 PowerShell 7；本机无 pwsh 时必须 `-p:SkipMvvmGate=true`，第二道闸门（架构 xUnit 6 条）仍随测试执行。
- **Lyrico 规则**：`DedupeTimestamps` 与 Android 现状一致——独立函数已备但不自动应用；`LyricsFilter` 只影响显示路径，写盘/导出仍读原始歌词。
- **视频导出**：MVP 仅竖屏 9:16、单曲；渲染依赖 Win2D + MediaFoundation（H.264/AAC），未做硬件编码回退与进度取消细化。
- **远程缓存**：旧哈希文件名为兼容保留；`lyrics/`/封面缓存未接 LRU（仅音频缓存 LRU + 上限）。
- **诊断包**：`recent-log.txt` 未列入 manifest（避免破坏既有计数断言）；只含日志与系统摘要，不含曲库/账号/密钥。
- **平台差异**：远程播放走整首缓存（非流式）；SMB 播放前复制到本地（MediaFoundation 不读 UNC）；标签写入用临时副本原子替换，网络卷退化为覆盖移动。
- **未移植**：MusicSourceRegistry（不补）、AudioCache 流式（待决策）、引擎自检工具（不补）。

## 6. 文档地图（哪份文档回答什么问题）

| 文档 | 回答什么问题 | 建议读者 |
| --- | --- | --- |
| [`WinUI-Port-Final-Status.md`](WinUI-Port-Final-Status.md)（本文件） | **一页式最终状态**：数字、明确不移植、剩余风险、文档地图 | 所有人（先读这份） |
| [`WinUI-Port-Matrix.md`](WinUI-Port-Matrix.md) | Kotlin → C# 逐模块进度、M0–M4.15 里程碑与对拍状态 | 想查某个模块移植到哪一步 |
| [`WinUI-Port-Fill-Verification.md`](WinUI-Port-Fill-Verification.md) | M4.1–M4.15 每一轮补移植交付、差异、已知边界（§19 = 收尾轮定格） | 想复核某轮改了什么 |
| [`WinUI-Port-Coverage-Audit.md`](WinUI-Port-Coverage-Audit.md) | 四层 246 文件覆盖率、未移植清单、Top10 待补 | 想知道「还差什么」 |
| [`WinUI-Port-Wiring-TODO.md`](WinUI-Port-Wiring-TODO.md) | 已就绪未接线、死代码/重复实现、明确不做 | 排下一轮任务 |
| [`WinUI-MVVM-Architecture.md`](WinUI-MVVM-Architecture.md) | Windows 分层、MVVM 三道闸门、新增页面清单 | 写代码前 |
| [`WinUI-M1-Verification.md`](WinUI-M1-Verification.md) / [`M2`](WinUI-M2-Verification.md) / [`M3-Remote`](WinUI-M3-Remote-Verification.md) / [`M4-Desktop`](WinUI-M4-Desktop-Verification.md) | 各里程碑构建/测试/实机验收记录 | 查历史验收证据 |
| [`Android-Full-Scan.md`](Android-Full-Scan.md) / [`Android-UI-Port-Ledger.md`](Android-UI-Port-Ledger.md) | Android 全量源码扫描、96 个 UI 文件逐文件状态 | 对照 Android 侧 |
| [`网易云音乐移植计划.md`](网易云音乐移植计划.md) / [`lyrico-验收清单.md`](lyrico-验收清单.md) | 网易云接口进度、Lyrico 插件验收项 | 专项复核 |
| [`../README.md`](../README.md) | 项目简介、构建/运行/发布命令 | 新用户 |

## 7. 归档约定

- 本文件为**最终状态唯一入口**；后续若继续迭代，先更新本文件第 1 节数字与第 3 节结论，再同步 Matrix/Coverage/Wiring。
- 「覆盖率数字」以 `WinUI-Port-Coverage-Audit.md` 为权威；「接线状态」以 `WinUI-Port-Wiring-TODO.md` 为权威；「逐轮验收」以 `WinUI-Port-Fill-Verification.md` 为权威。
- 本轮为文档归档轮：**未改任何实现代码，未新增测试**（测试数沿用 1203 实测值）。