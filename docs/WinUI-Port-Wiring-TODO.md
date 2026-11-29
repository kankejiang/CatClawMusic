# Core / Data 接线清点（未接线 + 死代码/重复实现）

- **清点时间**：2026-11-30（task-41）
- **范围**：`CatClawMusic.Core/**` 的 public 规则/服务，对照 `CatClawMusic.Data/**`、`CatClawMusic.WinUI/**` 与 `CatClawMusic.Tests/**` 的实际调用点（排除 bin/obj）。
- **口径**：`未接线` = 生产代码零调用但规则已完成；`仅测试使用` = 只有测试引用；`死代码/重复实现` = 无消费者或与现有实现重复；`有意不接` = 已决策保留不接。
- **基线**：`dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true` → 0 警告 0 错误；`dotnet test CatClawMusic.Tests -c Debug` → **1203 通过 / 0 失败**（定格时）。
- **收尾轮更新（2026-11-30 v2）**：W1 已接线（task-42，NowPlaying/FullLyrics 已接）、W2 已实现 MVP（task-40，Core 规则 + WinUI 服务 + 歌曲工具入口）、W3 服务已落地待接线（Data 已交 + 18 项测试，CompositionRoot/启动恢复未接）；**剩余未接线 5 项（W4–W8）**。

## 1. 结论摘要

| 分类 | 数量 | 说明 |
|---|---:|---|
| 已接线（抽样确认） | 15 | 含诊断环/回填 Range/许可页/更新/CatClaw 同步/插件/歌词规则等；其中 C2/C15 为部分接线（见 W4/W5） |
| **未接线** | **8** | 高 2（`LyricsFilter` 设置项假开关、`LyricVideoRules` 渲染进行中）、中 3、低 3 |
| 仅测试使用 | 6 组 | 其中 4 组与未接线项同源 |
| 死代码/重复实现 | 7 | 3 项明确不合并、2 项随 W1 收敛、2 项仅注释/可选 |

**最值得先做的一件事**：`LyricsFilter` 接线 —— 设置页「去掉空行」开关已经存在且默认打开，但全屏歌词/播放页/歌曲详情都没用它（歌曲详情另写了一份内联过滤）。这是「用户能看到开关、但行为不生效」的假开关，属于 bug 级接线缺口。

## 2. 已接线（抽样确认）

| # | 模块 | 规则/服务 | 调用方/接线点 | 说明 | 状态 |
|---|---|---|---|---|---|
| C1 | diagnostic | `DiagnosticRingBuffer` | `Data/Diagnostics/DiagnosticLogRing.cs` + `DiagnosticService.cs` + `DiagnosticPackageService.cs` | 日志先入 200 行环再落盘；诊断包带 `recent-log.txt` | 已接线 |
| C2 | audio | `AudioCacheRules`（LRU/上限） | `Data/Remote/RemoteCacheManager.cs` | `PlanEviction`/`SizeBytes`/`ClampSizeMb`/`PartExtension`/默认 500MB 全部生效 | 部分接线（其余成员见 W4） |
| C3 | library | `MetadataBackfillRules` | `Data/Remote/RemoteSourceService.cs` + `RemoteTagExtractor.cs` + `RemoteRangeReader.cs` | 头 256KB/2MB/尾 8MB Range + `LooksLikeAudio` 预检 + `Workers`/`PersistBatch` 分批落库 | 已接线（task-31 已落地） |
| C4 | licenses | `ThirdPartyNotices` | `WinUI/ViewModels/SettingsSectionViewModel.cs` + `SettingsSectionPage.xaml` + 复制命令 | 许可页列包名/版本/许可/URL，`BuildLicensesText` 供复制 | 已接线 |
| C5 | update | `UpdateService` / `UpdateRules` | `WinUI/CompositionRoot.cs` + `SettingsSectionViewModel.cs` | 检查更新卡片与服务 | 已接线 |
| C6 | remote | `CatClawServerSyncService` | `WinUI/CompositionRoot.cs` + `SettingsSectionViewModel.cs` | CatClaw Server 同步设置卡片 | 已接线 |
| C7 | plugin | `IPluginSourceAdapter` | `Data/Lyrics/LyricsSearchAggregator.cs` 内构造 `PluginLyricsSourceAdapter` | 在线歌词搜索聚合插件源候选 | 已接线 |
| C8 | plugin | `PluginManifestRules` | `Data/Plugins/PluginScanRules.cs` + `PluginInstaller.cs`（`manifest.ValidateForHost(...)` 扩展） | 插件扫描/安装校验 | 已接线 |
| C9 | netease | `OnlineQualityRules` | `Data/Netease/NeteaseService.cs` + `WinUI/ViewModels/NeteaseViewModel.cs`（扩展方法：`Next/ForRequest/Ladder/EapiLevel/DisplayName`） | 音质档位循环/未登录降档/显示名 | 已接线 |
| C10 | lyrics | `ILyricsTextRuleApplier` / `LyricsRuleEngine` / `DedupeTimestamps` | `WinUI/ViewModels/SongToolsViewModel.cs` + `Data/Lyrics/LyricsRulesText.cs` + `Data/SongTools/SongFileToolsService.cs` + `Data/Batch/BatchFileService.cs` | 预览与写盘共用唯一规则入口 | 已接线 |
| C11 | winui | `IMusicLibraryRefreshService` | `BatchViewModel` / `FullLyricsViewModel` / `NowPlayingViewModel` | 写回后刷新总线 | 已接线 |
| C12 | lyrics | `DesktopLyricSettings` / `DesktopLyricPresenter` / `DesktopLyricGeometry` | `WinUI/ViewModels/DesktopLyricsWindowViewModel.cs` + `DesktopLyricsWindow.xaml(.cs)` | 悬浮窗展示/拖动/几何 | 已接线 |
| C13 | download | `DownloadGate` / `DownloadRanges` / `DownloadResume` / `DownloadFiles` | `Data/Download/DownloadService.cs` + `DownloadCatalog.cs` | 并发/限速/断点/文件名 | 已接线 |
| C14 | batch | `BatchRules` / `PluginCoverSearchService`（`ICoverSource`、`IPluginSongSearch`） | `Data/Batch/BatchFileService.cs` 内部构造 `BatchCoverService`/`BatchMetadataService`/`PluginCoverSearchService` | 批量匹配/写回 | 已接线（虚拟机内部构造，无 DI 注册） |
| C15 | lyrics | `EditFieldVisibility` | `WinUI/ViewModels/SongToolsViewModel.cs` | 8 个字段可见性开关与保存时保留原值 | 部分接线（见 W5） |

## 3. 未接线清单

| # | 模块 | 规则/服务 | 状态 | 优先级 | 接线点与风险 | 建议 |
|---|---|---|---|---|---|---|
| W1 | lyrics | `LyricsFilter.WithoutEmptyLines` / `HasEmptyLines` | **已接线（task-42）**：NowPlaying/FullLyrics 已用；SongDetail 内联待收敛 | 高 | 设置页「去掉空行」开关**已存在且默认开**（`LyricsCleanupSettings.Cleanup.RemoveEmptyLines` + `SettingsSectionPage.xaml:1003`），但显示路径未应用：`FullLyricsViewModel` 直接 `lyrics.Lines.Select`；`NowPlayingViewModel` 把空行替换成空格；`SongDetailViewModel` 用内联 `if (!IsNullOrWhiteSpace)` 过滤。接线点：`LyricsService.GetLyricsAsync`（单一加载路径，需读 `ILyricsSettingsStore`）或三个 VM 加载后统一过滤。风险：改在 `LyricsService` 会影响写盘/导出读取路径，需确认只在显示前过滤。 | 下一轮第一优先：设置项当前是「假开关」 |
| W2 | video | `LyricVideoRules`（画布/时间轴/布局/换行/编码） | **已实现 MVP（task-40）**：WinUI 服务 + 歌曲工具入口；播放页 OnShareVideo 待接 | 高 | Core 规则已完成（task-37），WinUI 渲染（Win2D + MediaFoundation SinkWriter）由 winui 分支进行；接线点 `NowPlayingPage.xaml.cs` 的 `OnShareVideo`（当前只弹「请用系统分享/录屏」）。 | 跟随 winui 渲染任务验收；Core 侧无需再改 |
| W3 | playback | `QueueSnapshotCodec` / `PlayQueue.PlayQueueSnapshot` / `PlayQueue.Snapshot()` | **已落地待接线**：`PlayQueuePersistenceService` + `AppSettings.PlayQueueSnapshot` + 18 项测试已交，启动恢复未接 | 中 | `QueueSnapshotCodec` 只有 Core 与测试引用；`PlayQueue.Snapshot()` 无生产调用；`AppSettings` 无队列字段，`ShellViewModel`/`WasapiPlaybackService` 无启动恢复。桌面重启后队列丢失（Android 有恢复）。接线点：`ShellViewModel` 启动时 `Decode` → 播放服务恢复队列；保存时机在队列变更/退出。风险：恢复时歌曲可能已被删除，`Decode` 已返回空列表兜底。 | 优先级中；恢复放在 `ShellViewModel` 启动、播放器初始化之后；跳过已删除歌曲 |
| W4 | audio | `AudioCacheRules` 剩余成员：`CacheKey` / `ExtensionOfUrl` / `PartFileName` / `PreBufferSeconds` / `MinCacheSizeMb`/`MaxCacheSizeMb`（常量仅测试） | 部分未接线 | 中 | LRU/上限已接 `RemoteCacheManager`；但流式缓存服务（Android `AudioCache`：16 位 hex+扩展名命名、`.part`、预缓冲 10s）尚未移植，现有 `RemoteTrackCache`/`RemoteArtworkCache`/`RemoteLyricsCache` 各自实现 SHA256 命名（全 hex 无扩展名、`.part.<guid>`），与规则不一致。 | 先决策：做流式缓存服务则接这几个成员；不做则删/标注为「预留」并保持现有命名（见 D2「明确不做」） |
| W5 | lyrics | `EditFieldVisibility` 的 5 个字段：`AlbumArtist` / `DiscNumber` / `Composer` / `Lyricist` / `Comment` | 部分接线 | 中 | `SongToolsViewModel` 暴露 8 个可见性开关（`ShowAlbumArtist`/`ShowGenre`/`ShowDate`/`ShowTrackNumber`/`ShowDiscNumber`/`ShowComposer`/`ShowLyricist`/`ShowComment`），但编辑表单只有 Title/Artist/Album/Genre/Year/Track 六个数据属性，上述 5 个开关**没有对应输入列**（打开也看不到可编辑框）。 | 补 5 个 VM 属性 + XAML 行（标签写入 `TagEditorService` 已支持则直接接）；或暂时隐藏这 5 个开关，避免误导 |
| W6 | batch | `PluginCoverSearchService.InvalidateScanCache()` | 未接线 | 低 | 方法本身无调用方；`PluginCoverSearchService` 由 `BatchFileService` 每次批量操作构造，`_scanned` 缓存生命周期有限，所以影响小。接线点：插件安装/卸载/重载后（`PluginInstaller` 或设置页插件卡）调用。 | 低优先；若要接，需把服务实例提升为长生命周期或改成静态缓存 |
| W7 | theme | `MonetPalette` / `CoverFlow` / `FrostedFlow` | 未接线（仅测试） | 低 | WinUI 主题由 XAML 资源字典 + `WinUI/Effects/LiquidGlassScene.cs` + `ShaderCompiler.cs` + `DwmEffects.cs` 实现，没有消费 Core 这三套纯规则（取色/封面流/磨砂动画）。 | 默认不接：桌面端已用更合适的实现；若要统一「封面取色」，先做 UI 侧试点再决定是否接 `MonetPalette` |
| W8 | library | `SidecarRules`（窄集：歌词仅 .lrc/.ttml） | 未接线（有意） | 低 | Core 文件头注释已明确：Data 用 `RemoteSourceRules` 宽集（.lrc/.ttml/.xml/.krc/.qrc）覆盖远程入库；本地播放用 `LyricsFileLocator` 宽集；两套语义不同，**已决策不合并**。 | 维持现状；仅在文档/注释层标注（见「明确不做」） |

## 4. 仅测试使用清单

| # | 规则/服务 | 引用位置 | 原因 |
|---|---|---|---|
| T1 | `LyricsFilter` | Core + `LyricsFilterTests` | **已接线（W1）** |
| T2 | `QueueSnapshotCodec` | Core + `QueueSnapshotCodecTests` | 已被 `PlayQueuePersistenceService` 使用（W3 待启动接线） |
| T3 | `SidecarRules` | Core + `SidecarRulesTests` | 有意不接（见 W8） |
| T4 | `LyricVideoRules` | Core + `LyricVideoRulesTests` | **MVP 已接（W2）** |
| T5 | `MonetPalette` / `CoverFlow` / `FrostedFlow` | Core + 三个测试文件 | WinUI 已替代实现（见 W7） |
| T6 | `AudioCacheRules.CacheKey/ExtensionOfUrl/PartFileName/PreBufferSeconds` | Core + `AudioCacheRulesTests` | 流式缓存服务未移植（见 W4） |

## 5. 死代码 / 重复实现

| # | 项 | 类型 | 处理建议 |
|---|---|---|---|
| D1 | `RemoteSourceRules`（宽集）↔ `SidecarRules`（窄集） | 重复规则集 | 有意双轨：远程入库宽集、Android 窄集镜像；SidecarRules 注释写明「只报告不改」。不合并（语义不同，合并会丢 .xml/.krc/.qrc 远程识别或误收本地） |
| D2 | `RemoteTrackCache` / `RemoteArtworkCache` / `RemoteLyricsCache` 各自 SHA256 + `.part` 命名 ↔ `AudioCacheRules.CacheKey/PartFileName` | 重复实现且命名不一致 | **明确不统一**：现有缓存路径已落盘，改名会让用户缓存全部失效；`AudioCacheRules.CacheKey`（16 hex 前缀+扩展名）与 `RemoteTrackCache`（全 hex 无扩展名）不同属有意（Android 流式缓存 vs 桌面整首缓存） |
| D3 | `SongDetailViewModel` 内联空行过滤（`if (!string.IsNullOrWhiteSpace(line.Text))`）↔ `LyricsFilter` | 重复逻辑 | 随 W1 一起收敛：显示路径统一走 `LyricsFilter`，删内联判断 |
| D4 | `NowPlayingViewModel` 空行替换为空格（`line.Text` 空则 `" "`）↔ `LyricsFilter` | 绕过规则 | 随 W1 收敛；替换空格的目的是让逐字/卡拉OK 行不塌陷，过滤空行后自然不需要 |
| D5 | `NeteaseService.ParseQuality` 兜底 `Exhigh` ↔ `OnlineQualityRules` 默认档 | 轻微重复 | 低收益：可改为 `OnlineQualityRules` 提供 `ParseOrDefault(string?)`，但不改也不影响行为 |
| D6 | `DesktopLyricPrefsKeys`（Android SharedPreferences 键名镜像） | 无消费者常量 | 有意保留：文件头注明「Windows 持久化走 Data/AppSettings，这里只提供语义一致的常量」；不接，不算死代码 |
| D7 | `SettingsViewModel.ToggleDesktopLyricsCommand` ↔ `NowPlayingViewModel.ToggleDesktopLyrics()` | 双入口 | 非死代码：设置页旧命令与播放页菜单都调用 `IDesktopLyricsService`；可收敛但无正确性风险 |

## 6. 建议下一轮 Top 10

| # | 事项 | 价值 | 收益 | 动作 / 依赖 | 备注 |
|---|---|---|---|---|---|
| 1 | LyricsFilter 接显示路径 | 高 | 设置项「去掉空行」立刻生效；删掉 SongDetail 内联过滤与 NowPlaying 空格替代 | `LyricsService` 注入 `ILyricsSettingsStore`，或三个显示 VM 加载后统一过滤；注意写盘/导出仍读原始歌词 | 1 处接线 + 2 处去重，改动小、收益直接 |
| 2 | LyricVideoRules 接 NowPlayingPage 分享 | 高 | 让「分享歌词视频」从录屏引导变成真正导出 | winui 渲染任务（Win2D + MF SinkWriter）按 task-37 报告接线 | 依赖 winui 分支，不阻塞 Core |
| 3 | QueueSnapshotCodec 接启动恢复 | 中 | 桌面重启保留队列/当前曲 | `ShellViewModel` 启动 `Decode` → 播放服务；队列变更/退出时 `Encode` 到 AppSettings 或独立文件 | `PlayQueue.Snapshot()` 已就绪，`Decode` 对空/坏数据有兜底 |
| 4 | EditFieldVisibility 补 5 个数据列（或隐藏开关） | 中 | 修复「开关可见但无输入框」的 UI 误导 | `SongToolsViewModel` 补属性 + XAML 行；`TagEditorService` 需支持这些字段（先确认写回映射） | 若标签写到 song 模型字段有限，先只读展示也可 |
| 5 | AudioCache 流式缓存决策 | 中 | 决定是否补 Android 的边下边播/预缓冲 | 先评估桌面是否真的需要；需要则实现服务并接 `CacheKey/PreBufferSeconds`，不需要则删预留成员 | 桌面远程曲已整首下载+Range 读标签，流式缓存属体验增强 |
| 6 | InvalidateScanCache 接插件变更 | 低 | 插件安装/卸载后批量封面搜索立即看到新源 | 在 `PluginInstaller` 安装/卸载成功回调或设置页刷新插件卡时调用 | 服务实例生命周期短，收益有限 |
| 7 | 主题三件套归档 | 低 | 减少「Core 有规则但没人用」的疑惑 | 在 `MonetPalette/CoverFlow/FrostedFlow` 文件头标注「桌面端未接，WinUI 用 XAML/Effects 实现」，或试点接 `MonetPalette` 做封面取色 | 不必强接 |
| 8 | SidecarRules 定稿注释 | 低 | 避免下轮再次审计同一问题 | 保留双轨，在 `RemoteSourceRules` 顶部补一句「窄集见 SidecarRules，勿合并」 | 纯注释 |
| 9 | DedupeTimestamps 应用范围确认 | 低 | 确认「去重时间戳」设置只在写盘生效，显示路径不受影响 | 读 `LyricsRuleEngine` 调用链即可，无需改代码 | 文档确认 |
| 10 | 诊断包/日志环回归 | 低 | 确认 ring 在崩溃路径真的能取到最近 200 行 | 已有 `DiagnosticRingTests`；可在收尾冒烟时手动验证一次 | 无 |

## 7. 明确不做

| 项 | 原因 | 结论 |
|---|---|---|
| 合并 `RemoteSourceRules` 与 `SidecarRules` | 宽/窄集语义不同（远程入库 vs Android 镜像），合并会改变行为 | 保持双轨 + 注释 |
| 统一三个远程缓存的命名/目录 | 已落盘缓存路径变更会让用户缓存全部失效 | 保持现状；新缓存（若做流式）再按 `AudioCacheRules` 命名 |
| 把 `MonetPalette`/`CoverFlow`/`FrostedFlow` 接进 WinUI | 桌面已用 XAML + Win2D + DWM 实现，接纯规则层收益低 | 不接，文件头标注 |
| 把 `DesktopLyricPrefsKeys` 接进 Data | Windows 持久化走 `AppSettings`/`DesktopLyricSettingsStore`，键名无需一致 | 保留常量作 Android 对照 |
| 为 `NeteaseService.ParseQuality` 抽公共方法 | 行为已正确，重构成不必要风险 | 不动 |
| 收敛桌面歌词双入口 | 两处入口都走同一服务，无正确性问题 | 可选，不排期 |

---

维护约定：每完成一项「未接线 → 已接线」，同步更新第 3 节状态与第 1 节计数；「明确不做」项若产品需求变化需先改本表结论再动代码。

**收尾轮（v2）**：W1 已接线、W2 MVP 已接、W3 已落地待接线；剩余 W4–W8 五项按第 6 节排期。最终状态见 `docs/WinUI-Port-Final-Status.md`。