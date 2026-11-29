# Android ↔ Windows 覆盖审计

- **审计日期**：2026-11-30
- **最近刷新**：2026-11-30 v3（收尾轮：W1 歌词空行过滤已接播放页/全屏歌词、W2 歌词视频导出 MVP 已接线、W3 队列持久化服务已落地；全量测试 1203 绿。**覆盖率数字沿用 v2，未因本轮接线变化**）
- **范围（v2）**：`core/**`（83 个 .kt）+ `lyrico/**`（48）+ `lyrico-audiotag/**`（14）+ `app/**`（101）+ `data/**` 关键实现 ↔ `CatClawMusic.Core/**`、`CatClawMusic.Data/**`、`CatClawMusic.WinUI/**`
- **验收基线（v2）**：`dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true` → 0 警告 0 错误；`dotnet test CatClawMusic.Tests -c Debug` → **1126 通过 / 0 失败**（本轮提交时，含并行 agent 新增用例）
- **参考（已滞后）**：`docs/WinUI-Port-Matrix.md`、`docs/WinUI-Port-Fill-Verification.md`
- **本轮新增**：v1 = `Core/Audio/AudioCacheRules.cs`、`Core/Diagnostics/DiagnosticRingBuffer.cs`（13 个测试）；v2 = `Core/Licenses/ThirdPartyNotices.cs`（3 个测试）

> 状态口径：`已移植` = 纯规则/接口/实现已等价覆盖；`部分` = 核心已覆盖但仍有平台侧缺口或口径落后；`未移植` = Windows 完全没有对应（附原因/建议）；`已替代` = 由等价技术栈整体替代（如 TagLibSharp）；`平台专属` = Android 运行时机制/宿主，桌面端按设计不搬。

## 1. 结论摘要

### 1.1 core 覆盖（83 个文件）

| 状态 | 数量 | 占比 | 说明 |
|---|---:|---:|---|
| 已移植 | 67 | 80.7% | |
| 部分 | 9 | 10.8% | |
| 未移植 | 2 | 2.4% | |
| 平台专属 | 5 | 6.0% | |

### 1.2 data 层（按功能聚合 47 行）

| 状态 | 数量 | 说明 |
|---|---:|---|
| 已移植 | 32 | |
| 已替代 | 1 | |
| 部分 | 8 | |
| 未移植 | 3 | |
| 平台专属 | 3 | |

### 1.3 一句话结论

core 纯规则已基本补齐（67/83 已移植、9 部分）；剩余差距集中在**平台专属宿主**（5）与**两个明确未移植功能**（`MusicSourceRegistry`、`AudioCache`）。data 层所有用户功能均有 Windows 实现，但有三处口径落后需要收尾：`MetadataBackfill` 接线（task-31）、TagLib 替代后的头/尾窗口读取、RIFF/WAV 封面包判定。

## 2. core 逐文件对照表

| # | Android（core/） | Windows 对应 | 状态 | 说明 |
|---:|---|---|---|---|
| 1 | `AgentService.kt` | Core/AI/AgentService.cs + Data/AI/AgentToolKit.cs | 已移植 | Agent 主循环与工具分派；接口在 Core/Abstractions |
| 2 | `BrowserExtraction.kt` | Core/AI/PageExtraction.cs | 部分 | 静态 HTML 抽取已移植；JS 注入取 innerText 属浏览器宿主 |
| 3 | `BrowserNavigator.kt` | — | 平台专属 | WebView 宿主（会执行页面 JS）；桌面端用系统浏览器打开链接 |
| 4 | `BrowserPreview.kt` | — | 平台专属 | 悬浮预览窗，WinUI 无对应 UI |
| 5 | `ChatMemoryRules.kt` | Core/AI/ChatMemoryRules.cs | 已移植 | 记忆合并/提炼/上限 50 条 |
| 6 | `ChatPaging.kt` | Core/AI/ChatPaging.cs | 已移植 | 历史分页阈值 |
| 7 | `ChatSession.kt` | Core/AI/ChatSession.cs | 已移植 | 气泡状态机 + 分页（首屏 30 / 翻页 20） |
| 8 | `Conversation.kt` | Core/AI/Conversation.cs | 已移植 | 分段裁剪 + token 估算 |
| 9 | `DownloadEnqueuer.kt` | Data/AI/AgentToolKit.cs（下载工具） | 部分 | Android 是接口；Windows 由 Data/Download 服务直接实现，无独立接口 |
| 10 | `LibrarySnapshotRules.kt` | Core/AI/LibrarySnapshotRules.cs | 已移植 | 曲库快照排版 |
| 11 | `LlmModels.kt` | Core/AI/LlmModels.cs | 已移植 | LlmConfig / ChatMessage / ToolDefinition |
| 12 | `MusicSourceRegistry.kt` | — | 未移植 | 酷我/网易 eapi 取链 + AES 签名 + GBK 解析；Windows 用 NeteaseService/远程源替代 |
| 13 | `OpenAiCompatibleClient.kt` | Data/AI/OpenAiCompatibleClient.cs | 已移植 | 非流式 + SSE 流式 + 备用模型链 |
| 14 | `SseStreamParser.kt` | Core/AI/SseStreamParser.cs | 已移植 | tool_calls 按 index 合并、[DONE] |
| 15 | `ToolValidation.kt` | Core/AI/ToolValidation.cs | 已移植 | required 参数类型校验 |
| 16 | `WebSearch.kt` | Core/AI/WebSearchRules.cs + Data/AI/WebSearchClient.cs | 已移植 | Bing/百度/DDG + 可选 Exa（Windows 默认关） |
| 17 | `YukiWordLibrary.kt` | Core/AI/YukiWordLibrary.cs | 已移植 | 关键词回复 + 知识提示词 |
| 18 | `AudioCache.kt` | Core/Audio/AudioCacheRules.cs（本轮补纯规则） | 未移植 | Windows 无流式音频缓存服务；远程曲走整文件 RemoteTrackCache |
| 19 | `AppLog.kt` | Data/Diagnostics/DiagnosticService.cs + Core/Diagnostics/DiagnosticRingBuffer.cs（本轮补） | 部分 | 日志门面/落盘已移植；崩溃前 200 行环缓冲本轮补规则 |
| 20 | `CrashReportRules.kt` | Core/Diagnostics/DiagnosticModels.cs | 已移植 | 异常文本 + 脱敏 |
| 21 | `DiagnosticLogRules.kt` | Core/Diagnostics/DiagnosticModels.cs | 已移植 | 脱敏 / 格式化 / 文件名 |
| 22 | `DiagnosticReport.kt` | Core/Diagnostics/DiagnosticPackageRules.cs | 部分 | 诊断包系统摘要/清单已移植；Android 设备统计头（build/机型/首次安装）无对应数据源 |
| 23 | `DownloadGate.kt` | Core/Download/DownloadGate.cs | 已移植 | 并发/限速闸门 |
| 24 | `DownloadLimits.kt` | Core/Download/DownloadLimits.cs | 已移植 | 限速档位/并发范围 |
| 25 | `FileNames.kt` | Core/Download/DownloadFiles.cs | 已移植 | Windows 额外处理保留设备名/结尾点 |
| 26 | `RangeDownloader.kt` | Core/Download/DownloadRanges.cs + Data/Download/DownloadService.cs | 已移植 | Range 续传 + .part 元数据 |
| 27 | `EqualizerRules.kt` | Core/Equalizer/EqualizerRules.cs | 已移植 | 5 段增益/预设钳位 |
| 28 | `AudioTags.kt` | Core/Library/MetadataBackfillRules.cs（AudioTagSnapshot） | 已移植 | record 合并为回填用标签快照 |
| 29 | `LibraryInsightRules.kt` | Core/Library/LibraryInsightRules.cs | 已移植 | 曲库统计/洞察 |
| 30 | `MediaScanRules.kt` | Core/Library/MediaScanRules.cs | 已移植 | 扩展名/未知艺人/去重键 |
| 31 | `MetadataBackfill.kt` | Core/Library/MetadataBackfillRules.cs | 部分 | 规则已补；Data 回填仍整文件下载、只查 Duration<=0（待 task-31 接线） |
| 32 | `SidecarRules.kt` | Core/Library/SidecarRules.cs | 已移植 | 窄集 .lrc/.ttml；Data 另用宽集 RemoteSourceRules（已决策不合并） |
| 33 | `SongListRules.kt` | Core/Library/SongListRules.cs | 已移植 | 排序/过滤/分组规则 |
| 34 | `AmllParser.kt` | Core/Lyrics/AmllParser.cs | 已移植 | AMLL 逐行对齐 |
| 35 | `KrcParser.kt` | Core/Lyrics/KrcParser.cs | 已移植 | 酷狗 KRC |
| 36 | `LrcParser.kt` | Core/Lyrics/LrcParser.cs | 已移植 | LRC 标准格式 |
| 37 | `LyricMerging.kt` | Core/Lyrics/LyricMerging.cs | 已移植 | 同时间戳原文/译文合并 |
| 38 | `LyricsEncoding.kt` | Core/Lyrics/LyricsEncoding.cs | 已移植 | 编码探测/解码 |
| 39 | `LyricsFileLocator.kt` | Core/Lyrics/LyricsFileLocator.cs | 已移植 | 本地侧车查找（宽集合） |
| 40 | `LyricsFilter.kt` | Core/Lyrics/LyricsFilter.cs | 已移植 | 删空行；无变化返回原引用 |
| 41 | `LyricsModels.kt` | Core/Lyrics/LyricsModels.cs | 已移植 | LyricLine / Lyrics / Metadata |
| 42 | `LyricsState.kt` | Core/Lyrics/LyricsState.cs | 已移植 | 二分当前行 + 逐字填充进度 |
| 43 | `PlainTextLyrics.kt` | Core/Lyrics/PlainTextLyrics.cs | 已移植 | 纯文本歌词解析 |
| 44 | `RemoteLyrics.kt` | Data/Remote/RemoteLyricsCache.cs | 部分 | 远端歌词缓存逻辑在 Data；无 Core 规则层 |
| 45 | `TtmlParser.kt` | Core/Lyrics/TtmlParser.cs | 已移植 | TTML |
| 46 | `XmlSupport.kt` | Core/Lyrics/XmlSupport.cs | 已移植 | XML 轻量解析 |
| 47 | `ConnectionProfile.kt` | Core/Abstractions/RemoteSourceAbstractions.cs | 已移植 | 连接配置模型 |
| 48 | `Song.kt` | Core/Models/Song.cs | 已移植 | 歌曲模型 |
| 49 | `SongDetailFormat.kt` | Core/Models/SongDetailFormat.cs | 已移植 | 歌曲详情格式化 |
| 50 | `HtmlText.kt` | Core/Net/HtmlText.cs | 已移植 | 实体单趟解码 + 正文提取 |
| 51 | `RemoteHttp.kt` | Core/Net/RemoteHttp.cs | 部分 | 超时/重定向/UA 常量已移植；信任自签证书的 client 属平台 HTTP 栈（Windows 未采用 trust-all） |
| 52 | `UrlCredentials.kt` | Core/Net/UrlCredentials.cs | 已移植 | userinfo → Basic 头 + 百分号解码 |
| 53 | `NeteasePlaylistLink.kt` | Core/Netease/NeteasePlaylistLink.cs | 已移植 | 歌单链接解析 |
| 54 | `SongMatcher.kt` | Core/Netease/SongMatcher.cs | 已移植 | 网易云歌曲匹配 |
| 55 | `CrossfadeRules.kt` | Core/Equalizer/PlaybackFadeRules.cs | 已移植 | 淡入淡出相位/音量系数 |
| 56 | `ListenCounter.kt` | Core/Playback/ListenCounter.cs | 已移植 | 有效收听判定 |
| 57 | `PlayerApi.kt` | Core/Abstractions/PlaybackAbstractions.cs | 已移植 | 播放器接口 |
| 58 | `PlayerController.kt` | Data/Audio/WasapiPlaybackService.cs | 部分 | 平台播放实现；纯规则已拆到 Core/Playback |
| 59 | `PlayQueue.kt` | Core/Playback/PlayQueue.cs | 已移植 | 队列/随机/循环 |
| 60 | `PositionInterpolator.kt` | Core/Playback/PositionInterpolator.cs | 已移植 | 播放位置插值 |
| 61 | `PositionTicker.kt` | — | 平台专属 | ANR 规避用 UI 定时器；WinUI 用 DispatcherQueueTimer |
| 62 | `QueueSnapshotCodec.kt` | Core/Playback/QueueSnapshotCodec.cs | 已移植 | 队列快照持久化 |
| 63 | `RemoteAuthDataSources.kt` | Data/Remote/RemoteTrackCache.cs | 平台专属 | ExoPlayer 数据源；Windows 用 HTTP/UNC 取流 |
| 64 | `SleepTimerRules.kt` | Core/Playback/SleepTimerRules.cs | 已移植 | 定时关闭 |
| 65 | `PluginDirectoryScanner.kt` | Core/Plugins/PluginScanRules.cs | 已移植 | 插件目录扫描规则 |
| 66 | `PluginFraming.kt` | Core/Plugins/PluginFraming.cs | 已移植 | 帧协议 |
| 67 | `PluginManifest.kt` | Core/Plugins/PluginManifest.cs | 已移植 | manifest 校验 |
| 68 | `PluginMarketRules.kt` | Core/Plugins/PluginMarketRules.cs | 已移植 | 市场/版本比较 |
| 69 | `PluginMusicSource.kt` | Data/Plugins/PluginMusicHost.cs | 已移植 | 插件音源宿主 |
| 70 | `PluginPayloads.kt` | Core/Plugins/PluginPayloads.cs | 已移植 | 消息负载编解码 |
| 71 | `PluginProtocol.kt` | Core/Plugins/PluginProtocol.cs | 已移植 | 宿主 API 协议 |
| 72 | `PluginRegistry.kt` | Data/Plugins/PluginRegistry.cs | 已移植 | 已安装插件注册表 |
| 73 | `ProcessBuilderPluginProcess.kt` | Data/Plugins/PluginProcesses.cs | 已移植 | 进程宿主 |
| 74 | `ProcessPluginTransport.kt` | Data/Plugins/PluginTransports.cs | 已移植 | stdio 传输 |
| 75 | `SocketPluginTransport.kt` | Data/Plugins/PluginTransports.cs | 已移植 | socket 传输 |
| 76 | `SmbPath.kt` | Core/Remote/SmbPath.cs | 已移植 | UNC 路径规则 |
| 77 | `ListeningStatsRules.kt` | Core/Stats/ListeningStatsRules.cs | 已移植 | 收听统计聚合 |
| 78 | `PlayStatRules.kt` | Core/Stats/PlayStatRules.cs | 已移植 | 播放统计 |
| 79 | `CatClawTheme.kt` | WinUI 资源字典（无 Core 对应） | 平台专属 | 设计令牌/配色由 XAML 主题承担 |
| 80 | `CoverFlow.kt` | Core/Theme/CoverFlow.cs | 已移植 | 封面流体布局 |
| 81 | `FrostedFlow.kt` | Core/Theme/FrostedFlow.cs | 已移植 | 磨砂流体背景 |
| 82 | `MonetPalette.kt` | Core/Theme/MonetPalette.cs | 部分 | 调色板算法已移植；取色源不同（Android 壁纸 HSL，Windows 封面/默认主题） |
| 83 | `UpdateRules.kt` | Core/Update/UpdateRules.cs | 已移植 | 三段版本比较 + release 解析 |

## 3. data 层模块对照表（按功能聚合）

> Android `data/**` 共约 120 个 .kt；纯平台实现（Room DAO、Service、WebView、权限、Compose UI 宿主）不逐行列出，其余按功能合并。

| Android（data/） | Windows 对应 | 状态 | 说明 |
|---|---|---|---|
| `ai/ChatMemoryStore.kt` | Data/AI/JsonAiMemoryStore.cs | 已移植 | ai_memory.json PascalCase 跨端格式 |
| `ai/LlmConfigStore.kt` | Core/Settings/AppSettings.cs（AiConfigs） | 已移植 | 多模型配置持久化 |
| `ai/MusicAgentTools.kt` | Data/AI/MusicAgentTools.cs + LibraryAgentTools.cs + PlaybackAgentTools.cs | 已移植 | 曲库/歌单/播放控制工具 |
| `ai/MusicLibrarySnapshot.kt` | Core/AI/LibrarySnapshotRules.cs + Data/AI/LibraryAgentTools.cs | 已移植 | 曲库快照来源 |
| `ai/OkHttpLlmTransport.kt` | Data/AI/OpenAiCompatibleClient.cs | 已移植 | LLM HTTP + SSE |
| `ai/OkHttpSourceHttp.kt` | — | 未移植 | MusicSourceRegistry 配套的源站 HTTP（GBK/AES），随注册表一起不移植 |
| `ai/OkHttpWebGateway.kt` | Data/AI/WebSearchClient.cs + Data/AI/WebPageFetcher.cs | 已移植 | UA/Accept/400KB 限读 |
| `ai/PageFetcher.kt` | Data/AI/WebPageFetcher.cs | 已移植 | 返回原始响应 → Windows 收敛为正文结果 |
| `ai/PrefsSourceStorage.kt` | — | 未移植 | MusicSourceRegistry 配套的源配置存储 |
| `ai/SqliteWordSource.kt` | Core/AI/YukiWordLibrary.cs（内置词库） | 部分 | Windows 词库内置，无用户可编辑词库表 |
| `ai/WebViewBrowserNavigator.kt` | — | 平台专属 | WebView 宿主 |
| `backup/BackupJson.kt + BackupModels.kt + BackupService.kt` | Data/Backup/BackupService.cs + Core/Backup/BackupModels.cs | 已移植 | 备份序列化/恢复 |
| `backup/RoomBackupStore.kt` | Data/Repositories/*（SQLite 直读） | 已移植 | 无 Room 层，直接 SQLite |
| `db/**（Dao/Entities/SongMapper）` | Data/Db/CatClawDatabase.cs + Data/Repositories/* | 已移植 | 表结构/映射等价 |
| `diagnostic/CrashReporter.kt` | Data/Diagnostics/DiagnosticService.cs + WinUI App.xaml.cs | 部分 | Windows 崩溃写 last-crash.log；无 Android 的崩溃会话聚合 |
| `diagnostic/DiagnosticLogStore.kt + DiagnosticPackage.kt + RollingLogFile.kt` | Data/Diagnostics/DiagnosticService.cs + DiagnosticPackageService.cs + Core/Diagnostics/DiagnosticPackageRules.cs | 已移植 | 滚动/zip/清单已移植（写入器滚动档尚未接规则） |
| `download/**（DownloadSettings/TaskRegistry/JobTable/MusicDownloader/SourceDownloadManager）` | Data/Download/DownloadService.cs + Core/Download/* | 已移植 | 任务状态/断点/限速 |
| `equalizer/AndroidAudioFx.kt` | Core/Equalizer/* + Data/Audio/*SampleProvider.cs | 已移植 | Windows 用 WASAPI 效果链替代 AudioFx |
| `equalizer/AudioFxPreferences.kt` | Core/Settings/AppSettings.cs（Equalizer*/BassBoost/Loudness/Spatial） | 已移植 | 设置持久化 |
| `library/FileMusicScanner.kt + ScanTrack.kt` | Data/Library/FileLibraryScanner.cs | 已移植 | 增量扫描 + 侧车 |
| `library/LibraryScanner.kt` | Data/Library/FileLibraryScanner.cs | 已移植 | 多根目录版本 |
| `lyrics/Apev2Tag.kt + Id3v2Tag.kt + FlacOggTags.kt + VorbisTag.kt + Mp4Tag.kt + TagBytes.kt + AudioTagLyrics.kt` | TagLib#（第三方库，未自研） | 已替代 | Windows 直接使用 TagLib 读标签，无手写解析器 |
| `lyrics/DesktopLyricController.kt` | Core/Lyrics/DesktopLyricPresenter.cs + DesktopLyricGeometry.cs + WinUI DesktopLyricsWindow | 已移植 | 窗口参数/拖动/展示规则拆到 Core |
| `lyrics/DesktopLyricSettings.kt` | Core/Lyrics/DesktopLyricSettings.cs + Data/Lyrics/DesktopLyricSettingsStore.cs | 已移植 | 默认值/钳位/持久化 |
| `lyrics/DesktopLyricStatus.kt` | Core/Lyrics/DesktopLyricPresenter.cs（DesktopLyricDisplay） | 已移植 | 状态快照 |
| `lyrics/LyricsRefreshBus.kt` | WinUI/Services/MusicLibraryRefreshService.cs | 已移植 | 曲库写回刷新总线 |
| `lyrics/LyricsSettings.kt` | Core/Lyrics/LyricsCleanupSettings.cs + Data/Lyrics/LyricsSettingsStore.cs | 已移植 | 清洗/映射/艺人拆分设置 |
| `lyrics/OkHttpBytesFetcher.kt` | Data/Remote/RemoteLyricsCache.cs | 部分 | 远程歌词缓存取字节，逻辑在 Data |
| `lyrics/OnlineLyricsSource.kt` | Data/Lyrics/LyricsSearchAggregator.cs + LrclibClient.cs | 已移植 | LRCLIB 在线歌词 |
| `media/AudioBytesReader.kt + AudioHeadTags.kt + Mp4Window.kt` | TagLib# + Data/Remote/RemoteTrackCache.cs | 部分 | Windows 无头/尾窗口读取，走 TagLib 整文件 |
| `media/CoverFormats.kt` | — | 部分 | RIFF/WAV 封面容器判定未移植；Windows 封面写入未做该判定 |
| `media/CoverVersion.kt` | WinUI/Services/MusicLibraryRefreshService.cs + 播放器封面版本 | 部分 | 无独立全局版本号，并入刷新总线/SMTC 封面版本 |
| `media/RemoteCoverBackfiller.kt + RemoteImages.kt` | Data/Remote/RemoteArtworkCache.cs | 已移植 | 远程封面缓存 |
| `media/TagPicture.kt + CoverFormats 其余` | Data/Batch/EmbeddedCoverWriter.cs + CoverDownloader.cs | 已移植 | 封面嵌入/下载 |
| `netease/**（Api/Eapi/Weapi/Session/PlayUrl/Lyrics/Playlist 等）` | Data/Netease/* | 已移植 | 登录/搜索/播放链接/歌单导入 |
| `permission/AndroidPermissionProbe.kt + PermissionInventory.kt` | — | 平台专属 | Android 运行时权限 |
| `playback/PlayHistoryRecorder.kt` | Data/Repositories/ListeningSessionRecorder.cs | 已移植 | 收听记录 |
| `remote/CatClawServerClient.kt + CatClawServerImporter.kt` | Data/Remote/CatClawServerClient.cs + CatClawServerImporter.cs + CatClawServerSyncService.cs | 已移植 | CatClaw Server 源 |
| `remote/Http.kt + WebDavClient.kt + SubsonicClient.kt + *Importer.kt` | Data/Remote/WebDavClient.cs + SubsonicClient.cs + RemoteSourceService.cs | 已移植 | WebDAV/SMB/Subsonic 导入 |
| `remote/RemoteMetadataBackfiller.kt` | Data/Remote/RemoteSourceService.cs（BackfillMetadataAsync） | 部分 | 存在但口径落后（只查 Duration<=0、整文件下载） |
| `repository/**（library/playlist/netease/downloads/scan）` | Data/Repositories/* | 已移植 | 仓储层 |
| `service/MediaPlaybackService.kt + PlaybackSessionStarter.kt + NotificationIcons.kt` | Data/Audio/WasapiPlaybackService.cs + WinUI/Services/SystemMediaControlsService.cs | 平台专属 | 前台服务/通知→SMTC + 桌面播放 |
| `settings/AppearanceSettings.kt` | Core/Settings/AppSettings.cs + Core/Theme/* + WinUI 主题 | 部分 | 壁纸取色 HSL 平台专属；背景模式/透明度有对应 |
| `settings/CacheSettings.kt` | Core/Audio/AudioCacheRules.cs（本轮补纯规则） | 未移植 | 缓存上限设置无对应（随 AudioCache 服务一起待接） |
| `settings/LocalScanSettings.kt + SettingsReset.kt` | Core/Settings/AppSettings.cs（ScanFolders） | 已移植 | 扫描目录/重置 |
| `smb/**（SmbjReader/SmbShareLister/SmbStreamProxy/SmbUrl/SmbImporter）` | Data/Smb/SmbNativeClient.cs + Data/Remote/RemoteSourceService.cs（SMB 分支） | 已移植 | UNC 直读 |
| `update/UpdateService.kt` | Data/Update/UpdateService.cs | 已移植 | GitHub latest release + 三态结果 |

## 4. 未移植清单（原因 + 建议）

| 功能 / 文件 | 原因 | 建议 | 前置条件 |
|---|---|---|---|
| `core/ai/MusicSourceRegistry.kt` + `data/ai/OkHttpSourceHttp.kt` + `PrefsSourceStorage.kt` | 逆向抓取酷我/网易 eapi 播放链接（AES 签名、GBK 页面），上游随时改版；Windows 已有网易云官方接口与远程源 | ❌ **不建议补**（维护成本高、法律风险大） | 无 |
| `core/audio/AudioCache.kt` + `data/settings/CacheSettings.kt` | Windows 没有流式音频缓存服务；远程曲走整文件 `RemoteTrackCache` | ✅ **值得补**（纯规则本轮已就位：`AudioCacheRules`） | 播放器需要支持 Range 取流/网络源；AppSettings 增缓存上限字段 |
| `core/ai/BrowserNavigator.kt` + `BrowserPreview.kt` + `data/ai/WebViewBrowserNavigator.kt` | WebView 宿主、会执行页面 JS | ❌ 不建议（平台专属；Windows 用系统浏览器 + 静态抓取 `fetch_web_page`） | 无 |
| `core/playback/PositionTicker.kt`、`RemoteAuthDataSources.kt`、`data/service/*` | Android UI 定时器/ExoPlayer 数据源/前台服务与通知 | ❌ 不建议（WinUI 用 DispatcherQueueTimer + SMTC + WASAPI） | 无 |
| `data/permission/*`、MediaStore/SAF 相关扫描分支 | Android 运行时权限与媒体库 API | ❌ 不建议（Windows 用文件系统/文件夹选择器） | 无 |
| 手写标签解析器：`Id3v2Tag.kt`、`FlacOggTags.kt`、`VorbisTag.kt`、`Mp4Tag.kt`、`Apev2Tag.kt`、`TagBytes.kt`、`AudioTagLyrics.kt` | Windows 直接使用 TagLib# 读写标签 | ⚠️ 不建议补（替代已覆盖；仅 `AudioHeadTags`/`Mp4Window` 的 Range 读取能力另有价值） | 无 |
| `data/media/CoverFormats.kt`（RIFF ID3 判定） | WAV/AIFF 的封面只存在 RIFF 的 ID3 块里，TagLib 对无 ID3v2 块的 WAV 写 PICTURE 不可靠 | ⚠️ 条件性值得补（先确认 Windows 批量写 WAV 封面是否实际失败） | 复现用例 |
| `data/ai/SqliteWordSource.kt`（用户词库） | Windows Yuki 词库内置在 Core | ⚠️ 低优先（需要 SQLite 表 + 设置页） | 用户词库需求确认 |
| `core/diagnostic/DiagnosticReport.kt` 设备统计头 | Android 的 build 号/机型/首次安装字段在桌面无同源数据 | ❌ 不值得补（诊断包已有系统摘要/清单） | 无 |
| `data/settings/AppearanceSettings.kt` 壁纸 HSL 取色、`core/theme/CatClawTheme.kt` | 平台壁纸 API / Compose 主题 | ❌ 不建议（Windows 用封面取色 `MonetPalette` + XAML 资源字典） | 无 |

**统计**：core 未移植 2 项（MusicSourceRegistry、AudioCache）、平台专属 5 项、部分 9 项；data 聚合表未移植 3 项（MusicSourceRegistry 配套 2 项 + CacheSettings）、平台专属 3 项、部分 8 项。

## 5. 纯规则缺口与「值得补」排序

本轮把「看一眼就能确认缺失且极小」的两项补掉了：

| 新增文件 | 来源 | 内容 | 测试 |
|---|---|---|---|
| `CatClawMusic.Core/Audio/AudioCacheRules.cs` | `core/audio/AudioCache.kt` + `data/settings/CacheSettings.kt` | 缓存键（SHA256 前 16 位 + 扩展名）、上限钳位 100..15000 MB/默认 500、预缓冲 10s、`.part` 命名、LRU 淘汰计划 | `Tests/Core/AudioCacheRulesTests.cs` |
| `CatClawMusic.Core/Diagnostics/DiagnosticRingBuffer.cs` | `core/diagnostic/AppLog.kt`（RING_CAPACITY=200） | 崩溃前日志环（线程安全、旧→新取最近 N 行、空白忽略） | `Tests/Core/DiagnosticRingBufferTests.cs` |

仍有价值但本轮不做的纯规则/服务（按优先级）：

1. **AudioCache 服务本体**（高）：规则已就位，缺 Data 层流式缓存（下载中 `.part`、原子改名、LRU）。
2. **MetadataBackfill Data 接线**（高）：规则已就位（task-29），Data 仍整文件下载且只查 `Duration<=0`（task-31 已拆）。
3. **SidecarRules 宽/窄集**（中）：已决策「不合并」；审计轮在 `RemoteSourceRules` 注明 Windows 宽集是有意本地对齐。
4. **CoverFormats RIFF 判定**（低）：需先复现 WAV 封面写入失败。
5. 其余（设备统计头、壁纸取色、用户词库）不建议或低优先。

## 6. 后续里程碑（按依赖排序）

| 里程碑 | 内容 | 依赖 | 验收 |
|---|---|---|---|
| M1 Data 口径修复 | `MetadataBackfill`：查询条件补 `ArtistId=0`、头/尾 Range 读取、`Workers/PersistBatch` 常量接线 | task-31；`MetadataBackfillRules` 已就绪 | 缺歌手的远程曲可被回填；单曲只取头 256KB（必要时 2MB / 尾 8MB） |
| M2 AudioCache 服务 | Data 层流式缓存 + AppSettings 缓存上限 + 设置页入口 | `AudioCacheRules`（已交）；播放器 Range 取流 | 二次播放命中本地缓存；上限生效按 LRU 淘汰；`.part` 不泄漏 |
| M3 诊断闭环 | 崩溃报告附 `DiagnosticRingBuffer` 最近 200 行；滚动写入规则接到 `DiagnosticService` | `DiagnosticRingBuffer`（已交）、诊断包服务 | 崩溃包含崩溃前日志；日志文件按 5MB/3 份滚动 |
| M4 收尾 | 文档同步（本文件 + Matrix）、平台专属清单归档、覆盖率回归 | M1-M3 | 构建 0 警告 0 错误；全量测试绿；未移植项均有结论 |

## 7. 平台专属「不建议移植」归档

| 领域 | Android 文件 | Windows 对应做法 |
|---|---|---|
| 浏览器/WebView 宿主 | BrowserNavigator、BrowserPreview、WebViewBrowserNavigator | 系统浏览器打开链接 + `WebPageFetcher` 静态正文（不执行 JS） |
| 媒体库/权限 | MediaStore/SAF 扫描分支、permission/* | 文件系统扫描 + 文件夹选择器 |
| 通知/后台播放 | service/MediaPlaybackService、NotificationIcons、PlaybackSessionStarter | SMTC（SystemMediaControlsService）+ 进程内 WASAPI 播放 |
| 平台定时器/数据源 | PositionTicker、RemoteAuthDataSources | DispatcherQueueTimer + HTTP/UNC 取流 |
| 主题/壁纸取色 | CatClawTheme、AppearanceSettings.wallpaperHues | XAML 资源字典 + 封面取色 |

---

维护约定：本表与 `docs/WinUI-Port-Matrix.md` 冲突时以本文件为准；每次「未移植 → 已移植」变更需同时更新第 2/3 节与第 4 节统计。

## 8. lyrico 模块（48 个 .kt）

| 模块 | 文件数 | Android 代表文件 | Windows 对应 | 状态 | 说明 |
|---|---:|---|---|---|---|
| `search` | 4 | LrclibClient / LyricoSongParser / LyricsRanking / LyricsSearchService | Data/Lyrics/LrclibClient.cs + LyricsSearchAggregator.cs + Core/Lyrics/LyricsSearchRules.cs / LyricoSongParser.cs / LyricsRanking.cs | 已移植 | 在线歌词搜索/解析/排序 |
| `search（插件源）` | 2 | CoverSearchService / LyricoPluginSources | Data/Batch/BatchCoverService.cs + Data/Plugins/PluginCoverSearchService.cs | 部分 | 封面搜索合并进批量服务；插件源搜索并入插件宿主 |
| `batch` | 3 | BatchModels / BatchProcessors / BatchRunner | Data/Batch/* + Core/Batch/BatchRules.cs | 已移植 | 批量任务模型/执行/进度 |
| `write` | 3 | TagEditor / TagSyncService / SongMetadataRefreshBus | Data/SongTools/TagEditorService.cs + Data/Library/TagSyncService.cs + WinUI/Services/MusicLibraryRefreshService.cs | 已移植 | 标签读写/同步/刷新总线 |
| `write（安全写/歌词写回）` | 2 | SafeTagWriter / LyricsWriter | Data/SongTools/TagEditorService.cs（备份+原子替换）+ Data/Batch/BatchFileService.cs（歌词写回） | 部分 | 已合并进标签编辑/批量写回，无独立类型 |
| `settings` | 3 | LyricoSettings / LyricoSettingsStore / LyricsSettingsApplier | Core/Lyrics/LyricsCleanupSettings.cs + LyricsRuleEngine.cs + Data/Lyrics/LyricsSettingsStore.cs | 已移植 | 默认值/钳位/清洗/映射/艺人拆分 |
| `lyrics` | 1 | LyricoLyricsEncoder | Core/Lyrics/LyricsEncoder.cs | 已移植 | Lyrico 编码器 |
| `lyrics（模型/解析）` | 3 | LyricoLyrics / LyricoLyricsParser / LyricoToLyrics | Core/Lyrics/LyricsModels.cs + LrcParser/TtmlParser + LyricMerging.cs | 部分 | 模型合并进 Core Lyrics；Lyrico 专用解析入口合并 |
| `ui` | 6 | BatchViewModel / CoverMatchViewModel / LyricsMatchViewModel / MetadataEditViewModel / LyricoSettingsViewModel / SourcePluginViewModel | WinUI BatchPage/BatchViewModel + SongToolsPage/SongToolsViewModel + SettingsSectionPage/SettingsSectionViewModel | 已移植 | 匹配/编辑/规则/插件 UI 已并入批量、歌曲工具、设置 |
| `ui（许可页）` | 1 | ThirdPartyNotices | Core/Licenses/ThirdPartyNotices.cs（本轮补常量，无 UI） | 未移植 | 值得补（低）：只差设置页只读页 |
| `db` | 6 | LyricoDaos / LyricoEntities / LyricoDatabase / LyricoDatabaseModule / BatchDaos / BatchEntities | Data/Db/CatClawDatabase.cs + Data/Batch/* | 已替代 | 独立 Room 库合并进主 SQLite 库（无单独 lyrico.db） |
| `runtime` | 1 | LyricoJsEngine | Data/Plugins/JsPluginRunner.cs（Jint） | 已替代 | JS 引擎实现方式不同（Jint 替代 QuickJS） |
| `runtime（自检）` | 1 | LyricoEngineSmoke | — | 未移植 | 不值得补（开发期自检工具） |
| `plugin` | 10 | LyricoBootstrap / LyricoHost / LyricoHostApi / LyricoManifest / LyricoPluginLoader / LyricoScriptHost / PluginCatalog / PluginCatalogClient / PluginInstaller / PluginRegistry | Core/Plugins/* + Data/Plugins/* | 已移植 | 插件宿主/协议/市场/安装/注册表 |
| `di` | 2 | LyricoEntryPoint / LyricoModule | WinUI/CompositionRoot.cs | 已移植 | DI 装配 |

**lyrico 小计**：已移植 32、已替代 7、部分 7、未移植 2、平台专属 0（共 48）。

## 9. lyrico-audiotag 模块（14 个 .kt）

| Android 文件 | 文件数 | Windows 对应 | 状态 | 说明 |
|---|---:|---|---|---|
| `TagLib.kt` | 1 | TagLibSharp 2.3.0 | 已替代 | Android 侧是 TagLib JNI 绑定；Windows 用 TagLibSharp 直读 |
| `rw/AudioTagReader.kt + rw/AudioTagWriter.kt` | 2 | Data/SongTools/TagEditorService.cs + Data/Library/FileLibraryScanner.cs（TagLib） | 已替代 | 读写标签封装被 TagLibSharp File.Create/Save 取代 |
| `model/*（AudioTagData/AudioTagKeys/Metadata/Picture/PropertyMap/AudioProperties/AudioPropertiesReadStyle/AudioPictureType/AudioPictureListExt）` | 9 | TagLibSharp 的 Tag/File/图片 API + Core/Library/MetadataBackfillRules.AudioTagSnapshot | 已替代 | 模型层由 TagLibSharp 类型 + Core 快照替代 |
| `internal/FdUtils.kt` | 1 | — | 平台专属 | Android 文件描述符工具 |
| `androidTest/TagLibRoundTripTest.kt` | 1 | — | 平台专属 | Android 仪器测试 |

**lyrico-audiotag 小计**：已替代 12、平台专属 2（共 14，全部由 TagLibSharp 整体替代）。

## 10. app 模块（101 个 .kt）

| Android 文件/组 | 文件数 | Windows 对应 | 状态 | 说明 |
|---|---:|---|---|---|
| `CatClawApplication.kt` | 1 | WinUI/App.xaml.cs + CompositionRoot.cs | 已移植 | 应用启动/服务注册 |
| `MainActivity.kt` | 1 | WinUI/App.xaml.cs + ShellWindow.xaml + ShellViewModel | 已移植 | 单窗口壳 |
| `di/（AiModule/PlaybackModule）` | 2 | WinUI/CompositionRoot.cs | 已移植 | DI 装配 |
| `FfmpegFlacDecoder.kt` | 1 | —（WASAPI/MediaFoundation 解码） | 平台专属 | Android FFmpeg 扩展解码器 |
| `ui/CatClawRoot.kt` | 1 | ShellWindow/ShellViewModel | 已移植 | 根导航 |
| `ui/chat/ChatScreen.kt + ChatViewModel.kt` | 2 | AssistantPage/AssistantViewModel | 已移植 | AI 聊天 |
| `ui/chat/AgentBrowserPreview.kt` | 1 | — | 平台专属 | WebView 预览窗 |
| `ui/download/（2 个）` | 2 | DownloadsPage/DownloadsViewModel | 已移植 | 下载页 |
| `ui/equalizer/（2 个）` | 2 | SettingsSectionPage（equalizer 分区）+ Core/Equalizer | 已移植 | 效果设置合并进设置分区 |
| `ui/library/（3 个）` | 3 | LibraryPage/LibraryHubPage + NeteasePage 导入 | 已移植 | 曲库与导入 |
| `ui/lyrics/（13 个：Batch/CoverMatch/LyricsMatch/MetadataEdit/LyricoSettings/SourcePlugin/KaraokeFill…）` | 13 | Batch/SongTools/SongDetail/FullLyrics/NowPlaying/SettingsSection + KaraokeTextBlock | 已移植 | 匹配/编辑/规则/逐字歌词已并入 |
| `ui/lyrics/OpenSourceLicensesScreen.kt` | 1 | Core/Licenses/ThirdPartyNotices.cs（本轮补常量，无 UI） | 未移植 | 值得补（低） |
| `ui/netease/（5 个）` | 5 | NeteasePage/NeteaseViewModel | 已移植 | 在线音乐 |
| `ui/playback/PlayingViewModel` | 1 | NowPlayingViewModel | 已移植 | 播放页 VM |
| `ui/player/（4 个）` | 4 | NowPlayingPage/ShellWindow/控件 | 已移植 | 迷你播放器在壳内，定时器在播放页 |
| `ui/playlist/（3 个）` | 3 | PlaylistPage/PlaylistDetailPage | 已移植 | 歌单 |
| `ui/remote/RemoteViewModel` | 1 | RemotePage/RemoteViewModel | 已移植 | 远程源 |
| `ui/screen/（21 个）` | 21 | 22 个 WinUI 页面（按桌面单窗口重排） | 已移植 | 横屏舞台/Sheet 布局按桌面重排 |
| `ui/search/SearchViewModel` | 1 | DiscoverPage/DiscoverViewModel | 已移植 | 搜索并入发现页 |
| `ui/settings/（非权限 10 个）` | 10 | SettingsPage/SettingsSectionPage/BackupPage | 已移植 | 设置/备份/诊断/AI/桌面歌词 |
| `ui/settings/（PermissionManagement/PermissionViewModel）` | 2 | — | 平台专属 | Android 运行时权限 |
| `ui/share/（ShareArt/ShareCardRenderer/ShareOptionsSheet）` | 3 | NowPlayingPage 分享面板（Win2D 海报 + 系统分享） | 已移植 | 图片海报/系统分享 |
| `ui/share/LyricVideoExporter.kt` | 1 | — | 未移植 | 值得补（高）：需 Media Foundation MP4 编码 |
| `ui/song/（SongActionMenu/SongCollectionScreen/SongDetailScreen/SongRowList）` | 4 | SongDetailPage/SongToolsPage/控件 | 已移植 | 详情/菜单/列表 |
| `ui/song/SongShare.kt` | 1 | — | 未移植 | 值得补（中）：可复用系统分享 |
| `ui/stats/（2 个）` | 2 | StatsPage/StatsViewModel | 已移植 | 统计 |
| `ui/theme/（12 个）` | 12 | WinUI/Theme + Effects/LiquidGlassScene + DwmEffects | 已替代 | Compose 主题/液体玻璃改为 XAML+Win2D+DWM |

**app 小计**：已移植 82、已替代 12、部分 0、未移植 3、平台专属 4（共 101）。

## 11. 扩展后总覆盖率（按代码文件计）

| 层 | 文件数 | 已移植 | 已替代 | 部分 | 未移植 | 平台专属 | 有效覆盖（已移植+已替代） |
|---|---:|---:|---:|---:|---:|---:|---:|
| core | 83 | 67 | 0 | 9 | 2 | 5 | 80.7% |
| lyrico | 48 | 32 | 7 | 7 | 2 | 0 | 81.2% |
| lyrico-audiotag | 14 | 0 | 12 | 0 | 0 | 2 | 85.7% |
| app | 101 | 82 | 12 | 0 | 3 | 4 | 93.1% |
| **合计** | **246** | **181** | **31** | **16** | **7** | **11** | **86.2%** |

> data 层为功能聚合口径（47 行，非文件数）：已移植 32、已替代 1、部分 8、未移植 3、平台专属 3，不计入上表文件总数。

## 12. 待补清单 Top 10（按价值排序，含前置依赖）

| # | 待补项 | 层 | 价值 | 当前状态 | 前置依赖 / 说明 |
|---:|---|---|---|---|---|
| 1 | 歌词视频导出（LyricVideoExporter） | app/ui/share | 高 | 未移植（现引导录屏） | Win2D 已具备；需 Media Foundation H.264/MP4 SinkWriter（或 MediaTranscoder）逐帧编码 + 9:16 布局 |
| 2 | AudioCache 流式缓存服务 | core/audio + Data | 高 | 未移植（规则已交） | `AudioCacheRules` 已就绪；需播放器 Range 取流 + AppSettings 缓存上限 |
| 3 | MetadataBackfill Data 接线 | core/library + Data/Remote | 高 | 部分 | `MetadataBackfillRules` 已就绪；task-31 已拆；需 Range 头/尾读取 |
| 4 | 歌曲分享（SongShare） | app/ui/song | 中 | 未移植 | 可复用 NowPlaying 的系统分享（`ShareViaSystemAsync` / DataTransferManager） |
| 5 | 开源许可页（OpenSourceLicensesScreen） | app/ui/lyrics + lyrico/ui | 中 | 未移植（Core 常量已补） | `Core/Licenses/ThirdPartyNotices.cs` 已就绪；只需设置页加只读页 |
| 6 | 歌词/封面匹配独立页面 | lyrico/ui | 低 | 已并入歌曲工具/批量 | 若产品要求独立页面再拆；当前功能已覆盖 |
| 7 | 用户词库（SqliteWordSource） | data/ai | 低 | 部分（内置词库） | 需 SQLite 表 + 设置页；无用户需求前不补 |
| 8 | CoverFormats RIFF/WAV 封面包判定 | data/media | 低 | 部分 | 先复现 Windows 批量写 WAV 封面失败；TagLib 对无 ID3v2 块 WAV 不可靠 |
| 9 | 诊断日志独立页（DiagnosticLogScreen） | app/ui/settings | 低 | 已并入设置诊断卡 | 维持现状即可；诊断包已可导出 |
| 10 | 横屏舞台/FM 模式布局（PlaylistLandscape/FmModeSheet） | app/ui/screen | 低（不建议补） | 已替代 | 桌面单窗口布局更合适；FM 模式功能已在在线音乐页 |

## 13. 本轮补充：第三方许可清单规则

| 新增文件 | 内容 | 测试 |
|---|---|---|
| `CatClawMusic.Core/Licenses/ThirdPartyNotices.cs` | 直接依赖的包名/版本/许可标识/上游 URL（运行时 7 项 + 仅测试 3 项）；`Runtime` 过滤、`LicenseOf`、`FormatText`。不含许可证正文 | `Tests/Core/ThirdPartyNoticesTests.cs`（3 例） |

> 许可标识取自各 `.csproj` 直接依赖（TagLibSharp = LGPL-2.1-only，其余 MIT/Apache-2.0）；传递依赖以 NuGet 页面为准。

---

维护约定（v2）：每层新增/变更文件时同步更新第 2/3/8/9/10 节与第 11 节覆盖率；Top 10 变动需写明前置依赖。

## 14. 收尾轮增量注记（v3，2026-11-30）

- 覆盖率数字**不变**（v2 定格）：四层 246 个文件 — 已移植 181（73.6%）、已替代 31（12.6%）、部分 16（6.5%）、未移植 7（2.8%）、平台专属 11（4.5%），**有效覆盖（已移植+已替代）86.2%**；data 层功能聚合 47 行：已移植 32、已替代 1、部分 8、未移植 3、平台专属 3。
- 收尾轮新增的是**接线与文档**，不在 Android 文件对照范围内：
  - W1 `LyricsFilter` 已接 `NowPlayingViewModel` / `FullLyricsViewModel`（设置「去掉空行」实时生效）；
  - W2 `LyricVideoRules` 已接 WinUI `ILyricVideoExportService` + 歌曲工具入口（MVP）；
  - W3 `QueueSnapshotCodec` 已被 `Data/Playback/PlayQueuePersistenceService` 使用，启动恢复待接线；
  - `YukiWordSourceTests` +15、`PlayQueuePersistenceTests` +18，测试 1170 → **1203**。
- v2 的「未移植 7 项」中，**4 项已在后续轮次落地**：`ThirdPartyNotices`/`OpenSourceLicensesScreen` 已由许可页覆盖、`LyricVideoExporter` 已由视频导出 MVP 覆盖、`SongShare` 已由歌曲分享覆盖；表内 v2 状态保留作定格，**实质剩余未移植 3 项**（`MusicSourceRegistry`、`AudioCache` 流式服务、`LyricoEngineSmoke` 自检工具）与平台专属 11 项见 `docs/WinUI-Port-Final-Status.md`。
- 文档地图见 `docs/WinUI-Port-Final-Status.md`；本文件与 `WinUI-Port-Matrix.md` 冲突时以本文件为准。