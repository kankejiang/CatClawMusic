# CatClawMusic Windows 移植进度表

> 基线：Android `CatClawMusic.Android`（Kotlin / Compose，core + data + app）
> 目标：Windows `CatClawMusic.Core` + `CatClawMusic.Data` + `CatClawMusic.WinUI`
> 更新：2026-11-30（M0–M4 + M4.1–M4.15 补移植 + 收尾轮文档归档）

状态说明：

- **已对拍**：C# 实现 + xUnit/架构测试覆盖，行为按 Android 规格验证。
- **已移植**：代码已落地并能构建/运行，逐条覆盖见“对拍”列或实机验收记录。
- **已移植（Windows 范围）**：代码已落地并通过构建/实机验证；与 Android 的差异在备注中说明。

## 1. M0 架构底座

| Android | Windows | 状态 |
| --- | --- | --- |
| `app/src/.../CatClawApplication.kt`（Hilt） | `CatClawMusic.WinUI/App.xaml.cs` + `CompositionRoot.cs`（MS DI） | 已移植 |
| `di/*Module.kt` | `CompositionRoot.Build()` | 已移植 |
| `ui/CatClawRoot.kt`（导航壳） | `Views/ShellWindow.xaml` + `Services/NavigationService.cs` | 已移植 |
| `ui/theme/BackdropGlass.kt`、`GlassParts.kt` | `Effects/LiquidGlassScene.cs` + `Effects/LiquidGlass.hlsl` + `Interop/DwmEffects.cs` | 已移植（保留原骨架并实机编译验证） |
| `ui/theme/ThemeStore.kt`、`ThemeViewModel.kt` | `JsonSettingsStore` + `SettingsViewModel` | 已移植：主题/扫描/音量/播放模式/EQ；主题算法见 `Core/Theme/*` |
| MVVM 约束测试 | `CatClawMusic.Tests/Architecture/MvvmArchitectureTests.cs` + `tools/mvvm-check.ps1` + csproj `MvvmGate` | 已对拍（142 项全绿） |

## 2. Core（M1 + M2 子集）

| Android | Windows | 状态 | 对拍 |
| --- | --- | --- | --- |
| `core/model/Song.kt`（`SongSource` 序列） | `Core/Models/Song.cs` | 已对拍 | `PlayQueueTests` / `SongListRulesTests` / `SourceOrdinalParity` 相关断言 |
| `core/model/SongDetailFormat.kt` | `Core/Models/SongDetailFormat.cs` | 已对拍 | `SongDetailFormatTests`：时长/字节/码率/格式/日期（秒与毫秒）/歌词来源 |
| `core/model/ConnectionProfile.kt` | `Core/Models/LibraryModels.cs`（`ConnectionProfile` 记录）+ `Core/Remote/RemoteSourceRules.cs` | 已对拍 | `RemoteSourceRulesTests`（Origin/BaseUrl/默认端口/尾斜杠） |
| `core/playback/PlayQueue.kt` | `Core/Playback/PlayQueue.cs` | 已对拍 | `PlayQueueTests`（顺序/随机/单曲/列表循环/历史/移动/恢复） |
| `core/playback/SleepTimerRules.kt` | `Core/Playback/SleepTimerRules.cs` | 已对拍 | `SleepTimerRulesTests` 7 项（分钟夹取/淡出单调/等曲末/取消复位） |
| `core/playback/QueueSnapshotCodec.kt` | `Core/Playback/QueueSnapshotCodec.cs` | 已对拍 | `QueueSnapshotCodecTests`（`catclaw-queue-v1`） |
| `core/playback/ListenCounter.kt` | `Core/Playback/ListenCounter.cs` | 已对拍 | `LyricsStateTests`/播放历史用例 |
| `core/playback/PositionInterpolator.kt` | `Core/Playback/PositionInterpolator.cs` | 已移植（Windows 范围） | 由 `WasapiPlaybackService` 驱动进度插值 |
| `core/playback/PlayerApi.kt`、`PlayerController.kt` | `Core/Abstractions/PlaybackAbstractions.cs` + `Data/Audio/WasapiPlaybackService.cs` | 已移植（Windows 范围） | 播放/暂停/上一首（>3 秒回本曲开头）/下一首/进度/音量/模式/EQ；睡眠定时在服务内按秒推进，关页继续；位置取 `WasapiPlayer.GetPosition()`（设备已播字节）后经 `PositionInterpolator` 插值；Windows 按需解码 |
| `core/lyrics/LrcParser.kt` | `Core/Lyrics/LrcParser.cs` | 已对拍 | `LrcParserTests` |
| `core/lyrics/LyricMerging.kt` | `Core/Lyrics/LyricMerging.cs` | 已对拍 | `LrcParserTests`（同刻译文/同脚本连续句/逐字行） |
| `core/lyrics/LyricsEncoding.kt` | `Core/Lyrics/LyricsEncoding.cs` | 已对拍 | `LyricsEncodingAndLocatorTests` |
| `core/lyrics/LyricsModels.kt` | `Core/Lyrics/LyricsModels.cs` | 已对拍 | 解析/状态测试 |
| `core/lyrics/LyricsState.kt` | `Core/Lyrics/LyricsState.cs` | 已对拍 | `LyricsStateTests`（定位/逐字填充） |
| `core/lyrics/PlainTextLyrics.kt` | `Core/Lyrics/PlainTextLyrics.cs` | 已对拍 | `LyricsStateTests` |
| `core/lyrics/AmllParser.kt`、`TtmlParser.kt`、`KrcParser.kt` | `Core/Lyrics/AmllParser.cs`、`TtmlParser.cs`、`KrcParser.cs`、`XmlSupport.cs` | 已对拍 | `AmllParserTests` / `TtmlParserTests` / `KrcParserTests`（含 QRC） |
| `core/library/SongListRules.kt` | `Core/Library/SongListRules.cs` | 已对拍 | `SongListRulesTests`（排序/筛选/来源/协议/时长分桶） |
| `core/library/SidecarRules.kt` | `Data/Library/FileLibraryScanner.cs`（`SidecarLyrics`）+ `Core/Lyrics/LyricsFileLocator.cs` | 已对拍 | `ScannerAndLyricsTests` + `LyricsEncodingAndLocatorTests` |
| `core/equalizer/EqualizerRules.kt` | `Core/Equalizer/EqualizerRules.cs` | 已对拍 | `EqualizerRulesTests` 8 项；Windows 范围：5 段 BiQuad peaking |
| `core/stats/*`（播放统计规则） | `Core/Stats/PlayStatRules.cs`、`ListeningStatsRules.cs` | 已对拍 | `PlayStatRulesTests` + `ListeningStatsRulesTests` 15 项 |
| `core/backup/*`（备份模型） | `Core/Backup/BackupModels.cs`、`Abstractions/BackupAbstraction.cs` | 已移植（Windows 范围） | `BackupServiceTests` 3 项；五类内容子集 |
| `core/theme/MonetPalette.kt`、`FrostedFlow.kt`、`CoverFlow.kt` | `Core/Theme/MonetPalette.cs`、`FrostedFlow.cs`、`CoverFlow.cs` | 已对拍 | `ThemeProcessorTests`：HSL 夹取/主色相、流光渲染/计时、封面缩放/过饱和/模糊/裁剪 |
| `core/netease/*` | `Core/Abstractions/NeteaseAbstractions.cs`、`Core/Netease/OnlineQuality.cs` + `Data/Netease/*` | 已移植 | 网页 API/weapi 登录、搜索、歌单、FM、歌词；eapi 音质档位/红心/打卡/续期；`OnlineQualityTests` + 实机匿名播放 |
| `core/plugin/*`、`core/ai/*`、`core/download/*` | `Core/Plugins/*`、`Core/AI/*`、`Core/Abstractions/DownloadAbstractions.cs` | 已移植 | 插件 v2 清单/协议/扫描、OpenAI-compatible 对话、顺序下载；`PluginAndDiagnosticTests` |
| `core/remote/RemoteSourceRules.kt` 对应规则 | `Core/Remote/RemoteSourceRules.cs` | 已对拍 | 端口/扩展名/标题/父目录/侧车键；`RemoteSourceRulesTests` |

### 2.1 补移植：lyrico 批量 / 歌词编码 / 在线匹配 / 下载（2026-11-29）

| Android | Windows | 状态 | 对拍 |
| --- | --- | --- | --- |
| `lyrico/lyrics/LyricoLyricsEncoder.kt` | `Core/Lyrics/LyricsEncoder.cs` + `LyricsExportFormat.cs` | 已对拍 | `LyricsEncoderTests` 13 项：四种格式写出/回读、TTML 转义、10ms 精度、元数据标签 |
| `lyrico/batch/BatchModels.kt`（options/占位符/字段别名） | `Core/Abstractions/BatchAbstractions.cs` + `Core/Batch/BatchRules.cs` | 已对拍 | `BatchRulesTests`：占位符展开/文件名字符清洗/字段 set+clear/变化字段/操作 key |
| `core/download/DownloadLimits.kt` | `Core/Download/DownloadLimits.cs` | 已对拍 | 档位/归一/下一档/累计节流 `ThrottleDelayMs` |
| `core/download/DownloadGate.kt` | `Core/Download/DownloadGate.cs` | 已对拍 | 并发上限/调高唤醒/调低不打断/取消不泄漏名额 |
| `core/download/RangeDownloader.kt` | `Core/Download/DownloadRanges.cs` + `DownloadResume.cs` + `DownloadUrls.cs` | 已对拍 | Range 头/Content-Range/断点决策/ETag 版本/凭据转 Basic |
| `core/download/FileNames.kt` | `Core/Download/DownloadFiles.cs` | 已对拍 | 非法字符/Windows 保留名/截断/`.part` 命名 |
| `lyrico/search/LyricoSongParser.kt`、`LyricsRanking.kt` | `Core/Lyrics/LyricoSongParser.cs` + `LyricsRanking.cs` + `LyricsSearchRules.cs` | 已对拍 | `LyricsSearchTests` 29 项：归一/拆分/版本后缀/打分/去重/淘汰 |
| `lyrico/search/LrclibClient.kt`、`LyricsSearchService.kt` | `Data/Lyrics/LrclibClient.cs`（`ILyricsSearchService`） | 已对拍 | `LrclibClientTests` 12 项：请求参数/UA/JSON/超时/4xx/坏 JSON/网络失败/AutoMatch |
| `lyrico/write/TagEditor.kt`、`SafeTagWriter.kt` | `Data/SongTools/TagEditorService.cs`（`ITagEditor`） | 已移植（Windows 范围） | TagLibSharp 读写 + 差异写 + 回读校验 + 临时副本原子替换；`LYRICIST` 仅 ID3v2 支持 |
| `lyrico/batch/BatchProcessors.kt`（7 个操作） | `Data/Batch/BatchFileService.cs` | 已移植 4/7 | 重命名、批量改标签、歌词格式转换、匹配歌词（LRCLIB）真实可用；封面/元数据等待插件源；ReplayGain 与 Android 一样明确跳过 |


## 3. Data（M1 + M2 子集）

| Android | Windows | 状态 | 对拍 |
| --- | --- | --- | --- |
| `data/db/CatClawDatabase.kt` + `entity/*`（17 表） | `Data/Db/CatClawDatabase.cs` + `Db/Schema.sql` | 已对拍 | `SchemaParityTests`（17 表逐列比对参考 SQL） |
| `data/db/LibraryDao.kt`、`LibraryDaoSql.kt`、`SongMapper.kt` | `Data/Repositories/LibraryRepository.cs` + `SongSql.cs` | 已对拍 | `RepositoryTests`（歌曲/专辑/艺人/搜索/联表/详情/艺人专辑） |
| `data/db/PlaylistDao.kt` | `Data/Repositories/PlaylistRepository.cs` | 已对拍 | `RepositoryTests`（增删歌曲/SongCount；M2 新建/改名/删除/加歌/移除） |
| 收藏（LibraryDao 内） | `Data/Repositories/FavoriteRepository.cs` | 已对拍 | `RepositoryTests.FavoriteToggleRoundTrips`；M2 收藏 Tab |
| 最近播放（`PlayHistoryRecorder.kt`） | `Data/Repositories/HistoryRepository.cs` | 已对拍 | `RepositoryTests.HistoryRecentDeduplicatesSongs`；M2 最近 Tab |
| `data/library/FileMusicScanner.kt`、`LibraryScanner.kt`、`ScanTrack.kt` | `Data/Library/FileLibraryScanner.cs`（TagLibSharp） | 已移植（Windows 范围） | `ScannerAndLyricsTests`（插入/更新/移除/侧车歌词/无标签兜底）；Windows 使用文件扫描与元数据补全；MediaStore 无对应 API |
| `data/media/TagPicture.kt`、`CoverFormats.kt` | `FileLibraryScanner.WriteCover` + 缓存目录 | 已移植（Windows 范围） | 本地嵌入封面 + 远程封面缓存 |
| `data/lyrics/LyricsReader.kt`、`LyricsSettings.kt` | `Data/Lyrics/LyricsService.cs` | 已移植（Windows 范围） | LRC/TTML/AMLL/KRC/QRC/内嵌纯文本；远程侧车/网易云歌词缓存 |
| `data/service/MediaPlaybackService.kt`、`PlaybackSessionStarter.kt` | `Data/Audio/WasapiPlaybackService.cs`（NAudio WASAPI） | 已移植（Windows 范围） | 实机播放验证；EQ 已接；Windows 按需解码与系统媒体控制 |
| `data/equalizer/*` | `Data/Audio/EqualizerSampleProvider.cs` + `WasapiPlaybackService` | 已移植（Windows 范围） | Windows 范围：5 段 BiQuad peaking |
| `data/stats/*` | `Data/Repositories/StatsRepository.cs`、`ListeningSessionRecorder.cs` | 已对拍 | `StatsRepositoryTests` + 实机统计页；旧 `PlayHistory` 一次性回填 |
| `data/backup/*` | `Data/Backup/BackupService.cs` | 已对拍 | `BackupServiceTests`：zip/json/封面/标题匹配/汇总重算 |
| `data/settings/LocalScanSettings.kt`、`AppearanceSettings.kt` | `Data/Settings/JsonSettingsStore.cs` + `Core/Settings/AppSettings.cs` | 已对拍 | `SettingsStoreTests`（round-trip/缺文件/坏 JSON 回退；M2 增 EQ 字段） |
| `data/repository/scan/ScanRepository.kt` | `FileLibraryScanner` 增量 upsert | 已移植（Windows 范围） | 用 FilePath 唯一 + mtime/size 判定 |
| `data/diagnostic/*`、`data/download/*` | `Data/Diagnostics/DiagnosticService.cs`、`Data/Download/DownloadService.cs` | 已移植 | 滚动日志/脱敏/诊断包、顺序下载；`PluginAndDiagnosticTests` |
| `data/db/ConnectionDao.kt` | `Data/Repositories/ConnectionRepository.cs` | 已对拍 | `RemoteSourceTests`：CRUD/启停/删除 |
| `data/remote/WebDavClient.kt` | `Data/Remote/WebDavClient.cs` | 已移植（Windows 范围） | PROPFIND/301 重放/infinity 回退/Basic/XML；读取/导入，写操作由服务器侧管理 |
| `data/remote/SubsonicClient.kt` | `Data/Remote/SubsonicClient.cs` | 已移植（Windows 范围） | ping/专辑列表/专辑歌曲/stream/cover/`getLyricsBySongId`；并发由宿主串行化；8 路以上大批量由连接池控制 |
| `data/remote/WebDavImporter.kt`、`SubsonicImporter.kt` | `Data/Remote/RemoteSourceService.cs` | 已移植（Windows 范围） | 导入 Songs/Artist/Album/RemoteId 去重；Navidrome 并排歌词；WebDAV/SMB 元数据补全已接 |
| `data/remote/RemoteTrackCache.kt`（Android 流式缓存） | `Data/Remote/RemoteTrackCache.cs` | 已移植（Windows 范围） | HTTP 完整下载；SMB UNC 复制到本地 |
| `data/media/CoverFormats.kt`（远程封面） | `Data/Remote/RemoteArtworkCache.cs` | 已移植（Windows 范围） | WebDAV 侧车 / Navidrome getCoverArt 落本地；缓存清理由 `RemoteCacheService` 负责 |
| `data/lyrics/LyricsReader.kt`（远程侧车） | `Data/Remote/RemoteLyricsCache.cs` | 已移植 | WebDAV LRC/TTML 侧车 + Navidrome 三种歌词形态落本地并写 LyricsPath |
| `data/remote/SmbjReader.kt`、`SmbStreamProxy.kt` | `Core/Remote/SmbPath.cs` + `Data/Smb/SmbNativeClient.cs` + `RemoteSourceService` | 已移植（Windows 范围） | Windows 原生 mpr.dll 会话/枚举/UNC；`\\localhost\D$` 实机导入播放；域账号/NAS 需用户共享环境 |
| Android 远程缓存管理 | `Data/Remote/RemoteCacheService.cs` | 已移植 | 音频/封面/歌词分类统计；按类型清理；设置页两个清理入口 |
| `data/netease/*` | `Data/Netease/*` | 已移植 | weapi 登录、Cookie/密码/短信、搜索、歌单、FM、歌词；eapi 取链/音质/红心/打卡/续期 |

### 3.1 补移植：下载断点续传/并发/限速（2026-11-29）

| Android | Windows | 状态 | 对拍 |
| --- | --- | --- | --- |
| `data/download/RangeDownloader.kt`（Range 与断点） | `Data/Download/DownloadService.cs`（`IDownloadManager`） | 已对拍 | `.part` + `.part.json` 断点元数据；206/200/416 分支；ETag/Last-Modified 版本校验；截断保留断点；取消可续传 |
| Android 下载并发/限速设置 | `Data/Download/DownloadService.cs` + `IDownloadManager` | 已对拍 | `DownloadGate` 并发闸门（1..5，运行中可调）、累计式限速（0=不限）、批量失败隔离；设置页档位持久化到 `AppSettings.DownloadSpeedKbps/DownloadConcurrency` |
| Android 下载文件过滤 | `Data/Download/DownloadCatalog.cs` | 已对拍 | `.part`/`.part.json` 不再当歌曲列出，但计入已用空间 |


## 4. WinUI（M1 + M2 + 非播放 UI 第二轮）

| Android | Windows | 状态 |
| --- | --- | --- |
| `ui/CatClawRoot.kt` | `Views/ShellWindow.xaml`（92px 玻璃侧栏 + 47px 底部播放条） | 已移植，四 tab + 底部设置，实机启动 |
| `ui/screen/LibraryScreen.kt`、`LibraryListPage.kt`、`LibraryDetailPage.kt` | `Views/LibraryHubPage.xaml`（资料库枢纽）+ `LibraryPage.xaml`（五 Tab）+ `LibraryDetailPage` | 已移植：枢纽/列表/排序/搜索/点播/详情；侧栏入口已按 Android 改为“音乐库” |
| `ui/screen/DiscoverScreens.kt`、`SearchScreen.kt`、`SearchDiscoverParts.kt` | `Views/DiscoverPage.xaml` + `DiscoverViewModel.cs` | 已移植横屏舞台：问候、英雄卡、推荐歌曲/专辑/艺人、内联搜索（历史/热词/分类结果） |
| `ui/song/SongDetailScreen.kt` | `Views/SongDetailPage.xaml` + `SongDetailViewModel.cs` | 已移植三栏：返回/封面/标题艺人/元数据胶囊/歌词/操作；更多菜单接歌词匹配/封面匹配/标签编辑 |
| `ui/screen/PlayingScreen.kt`、`PlayingParts.kt`、`ui/playback/PlayingViewModel.kt`、`ui/song/SongActionMenu.kt` | `Views/NowPlayingPage.xaml` + `NowPlayingViewModel.cs` | 已移植：`LandscapeNowPlaying` 双栏（`48/8/48/20`、1:1.15、32）、460 封面 + 350ms Crossfade、28/14 标题、整首歌词 17/14/13 + 32% 滚动、自绘 22dp 进度、六控制 72/12/44/64/34、心形收藏；底部全宽更多菜单、队列弹层、睡眠定时、分享面板（1080×1240 海报/视频入口/系统分享） |
| `ui/screen/QueueScreen.kt` | 播放页内联 `QueueOverlay` + `QueueViewModel.cs`；独立 `QueuePage.xaml` 保留 | 已移植：双 Tab、点播、移出、拖拽重排、模式条、清空确认 |
| `ui/screen/PlaylistLandscape.kt`、`PlaylistParts.kt`、`PlaylistShelf.kt` | `Views/PlaylistPage.xaml` + `PlaylistDetailPage.xaml` | 已重做横屏：21sp 标题/竖线/副标题/38 新增钮、0.6/1 主卡+货架、列表/详情/新建/改名/删除/加歌/移除 |
| `ui/download/DownloadsScreen.kt` | `Views/DownloadsPage.xaml` + `DownloadsViewModel.cs` | 已重做：三格统计、路径/已用/限速/并发、任务卡、空状态；下载仍为顺序单任务 |
| `ui/lyrics/BatchScreen.kt`、`BatchTasksScreen.kt` | `Views/BatchPage.xaml` + `BatchViewModel.cs` + `Data/Batch/BatchFileService.cs` | 已重做：选歌/搜索/7 操作 chips/参数/开始；任务卡、进度、成功/跳过/失败、逐项结果；仅“重命名文件”有真实处理器 |
| `ui/chat/ChatScreen.kt`、`ChatViewModel.kt` | `Views/AssistantPage.xaml` + `AssistantViewModel.cs` | 已全量重做：Yuki 头像、左右气泡、22 圆角输入、发送/停止、自动滚底 |
| `ui/screen/SettingsScreen.kt`、`SettingsViewModel.kt` | `Views/SettingsPage.xaml` + `SettingsViewModel.cs` | 已重做双栏枢纽：左外观/音源，右扩展/系统 |
| `ui/screen/SettingsAppearancePage.kt`、`SettingsDesktopLyricPage.kt`、`SettingsGeneralPage.kt` | `Views/SettingsSectionPage.xaml` + `SettingsSectionViewModel.cs` | 已移植：四色板/桌面歌词开关/音量/5 段 EQ/缓存/52 语言下拉 |
| `ui/settings/LocalMusicSettingsScreen.kt`、`AboutScreen.kt`、`DiagnosticLogScreen.kt`、`AiSettingsScreen.kt` | `Views/SettingsSectionPage.xaml` | 已移植：目录/扫描、关于/开源许可、诊断导出、AI 接口/Key/模型 |
| `ui/settings/BackupRestoreScreen.kt` | `Views/BackupPage.xaml` + `BackupViewModel.cs` | 已移植（Windows 范围）：五类内容/目录列表/确认恢复 |
| `ui/stats/ListeningStatsScreen.kt` | `Views/StatsPage.xaml` + `StatsViewModel.cs` | 已移植：范围/指标/趋势/时段/常听歌曲/常听歌手 |
| `ui/netease/*`、`ui/remote/*`、`ui/screen/FmModeSheet.kt` | `Views/NeteasePage.xaml` + `Views/RemotePage.xaml` | 已移植：远程连接/测试/导入/补全/启停/删除；网易云登录/搜索/歌单/FM/播放/音质/红心/下载；FM 模式下拉（3 漫游 + 42 场景，直传 mode/subMode） |
| `ui/lyrics/LyricsMatchScreen.kt`、`CoverMatchScreen.kt`、`MetadataEditScreen.kt` | `Views/SongToolsPage.xaml` + `SongToolsViewModel.cs` + `Data/SongTools/SongFileToolsService.cs` | 已移植为三面板：歌词路径/选择/写入、封面预览/写入、6 字段 TagLib 标签；远程曲目拒绝写盘 |
| `ui/share/*` | `NowPlayingPage` `ShareOverlay` + `RenderTargetBitmap` | 已移植：高光歌词 1080×1240 PNG、歌词视频入口、系统分享；视频文件需系统录屏/外部工具 |
| `ui/equalizer/SoundEffectsScreen.kt` | 设置通用子页 5 段 EQ + 预设/重置 | 已合并：EQ 曲线实时生效；BassBoost/Loudness/Spatial 走 Windows 系统音频等价 |
| `ui/theme/*` 其余玻璃/主题 | `App.xaml` + `Effects/LiquidGlassScene.cs` + `EffectsLabPage` | 已移植（Windows 范围）：深蓝调色板、玻璃卡、发丝线；液态镜头/流动背景用 Acrylic/折射层等价 |

### 4.2 补移植：工具页/批量/下载 UI 接线（2026-11-29）

| Android | Windows | 状态 |
| --- | --- | --- |
| `lyrics/LyricsMatchScreen.kt`（候选/试听/写入） | `SongToolsPage` 歌词面板新增「在线搜索歌词」+ 候选列表 + 预览 + 写入内嵌/侧车；`SongToolsViewModel` 走 `ILyricsSearchService`（LRCLIB） | 已移植（从「仅选本地 .lrc」升级为真实候选匹配） |
| `lyrics/BatchScreen.kt`（改标签字段/格式） | `BatchPage` 新增「字段=值」「清空字段」输入；`MatchLyrics`/`EditTags`/`LyricsFormat`/`RenameFiles` 四种操作真实执行 | 已移植 4/7 |
| `download/DownloadsScreen.kt`（限速/并发） | `DownloadsPage` 限速与并发行可点击切换（0/256/512/1024/2048/4096 KB/s、1..5），写入 `IDownloadManager` 并持久化 | 已移植 |


### 4.1 文档台账

- `docs/Android-Full-Scan.md` 第 6 节列出已搬 UI 面与源码行数。
- `docs/Android-UI-Port-Ledger.md` 给出 96 个 UI 文件的逐文件状态：87 逐行/合并、9 平台替代、0 未移植、0 部分。
- `docs/WinUI-Port-Coverage-Audit.md`（四层覆盖率）、`docs/WinUI-Port-Wiring-TODO.md`（接线清单）、`docs/WinUI-Port-Final-Status.md`（一页式最终状态）为收尾轮归档。
- 本轮没有把“批量操作全实现”写进结论：只有重命名有真实文件处理器，其余六项在任务卡中逐首标记“跳过”。

## 5. 里程碑状态

| 里程碑 | 状态 | 说明 |
| --- | --- | --- |
| M0 架构底座 | 完成 | 四工程 + solution + DI + 三道闸门 + 文档 |
| M1 可运行闭环 | 完成 | 扫描 → 列表 → 点播 → 正在播放/队列/设置；实机通过 |
| M2 曲库完整与歌词 | 完成 | 五 Tab/详情/歌单/AMLL/TTML/KRC/全屏歌词/统计/5 段 EQ/备份；92 项测试，验收见 `WinUI-M2-Verification.md` |
| M3 在线与远程 | 完成 | WebDAV/Navidrome/SMB 连接、测试、导入、远程缓存播放、封面、Navidrome 歌词、WebDAV/SMB 元数据补全、缓存统计/清理、网易云在线音乐；142 项测试，验收见 `WinUI-M3-Remote-Verification.md` + `WinUI-M4-Desktop-Verification.md` |
| M4 特效与智能化 | 完成 | Monet/FrostedFlow/CoverFlow 算法 + 桌面歌词置顶窗口 + AI 助手 + 插件 v2 + 诊断包 + 自包含发布/安装包脚本；142 项测试 |
| M4.1 补移植 | 完成 | lyrico 批量处理器 4/7（重命名/改标签/歌词格式/匹配歌词）、歌词编码器、LRCLIB 在线歌词匹配、TagLib 安全写标签与内嵌歌词、下载 Range 断点续传 + 并发闸门 + 限速；**241 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.2 补移植 | 完成 | AI Agent 子系统（SSE 流式/会话持久化/长期记忆/工具编排/多模型配置）、音效 DSP（低音/响度/环绕/淡入淡出 + 设置页接线）、扫描误删修复、网易云歌单匹配与链接解析；**476 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.3 补移植 | 完成 | AI Agent 工具集（17 个 IAgentTool）+ 助手页 ChatSession 化（工具步骤/歌曲卡片/翻页历史/停止）+ AI 设置页多模型/记忆/测试连接 + 音乐库音质分布卡；**508 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.4 补移植 | 完成 | 联网搜索（HTML 实体/三源解析/`web_search` 工具/提示词恢复）、插件运行时（v2 协议帧/进程与套接字传输/安装器/市场/歌词源聚合进 `ILyricsSearchService`）、`IPlaybackService.Enqueue` 原生入队、长期记忆写回；**643 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.5 补移植 | 完成 | Node.js 脚本插件运行时（v2 行协议/`module.exports` 映射/工厂分流）、插件中心 UI（安装 ZIP/市场/启动/卸载/状态）、Windows 系统媒体控制 SMTC（任务栏媒体弹窗/媒体键/封面/进度回灌）；**657 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.6 补移植 | 完成 | 检查更新（版本/Release 解析 + 三态结果 + 关于页更新卡）、网易云歌单导入本地库（本地匹配优先/在线曲入库/事务/同名序号 + Netease 页入口）；**730 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.7 补移植 | 完成 | AI 抓取网页正文 `fetch_web_page`（HTML 正文抽取/抓取客户端/工具/提示词）、批量匹配封面（插件封面源/下载/内嵌写入/应用内回落）、批量匹配元数据（merge 三规则/曲库行同步）；**813 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.8 补移植 | 完成 | 歌词规则引擎（清洗/艺人拆分/字符映射/字段可见性）+ 设置持久化与批量/歌曲工具应用 + 设置页「歌词规则」卡 + 歌曲工具预览=写回一致性；**857 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.9 补移植 | 完成 | 标签写回曲库同步（TagSyncService）、歌曲工具字段可见性、诊断包导出（滚动/收集规则 + zip + 关于页诊断卡）；**910 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.10 补移植 | 完成 | 桌面歌词设置/展示/几何规则、CatClaw Server 远程源（客户端+导入器）、元数据写回刷新总线（跨页面刷新播放页/歌词页）；**965 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.11 补移植 | 完成 | Core 规则补齐（歌词空行过滤/远程侧车/元数据回填）、桌面歌词设置持久化、CatClaw Server 设置同步门面；**1087 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.12 补移植 | 完成 | 桌面歌词完整设置面板与悬浮窗行为、远程元数据回填接线（缺歌手修复/分批/判据）、覆盖审计文档 + 音频缓存/日志环规则；**1110 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.13 补移植 | 完成 | 远程回填 Range 取头（256KB/2MB/8MB 四级 + Header 解析）、CatClaw Server 设置卡（测试连接/同步/状态）、覆盖审计 v2（core/lyrico/audiotag/app 有效覆盖 86.2%）、第三方许可常量；**1126 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.14 补移植 | 完成 | 开源许可页 + 歌曲分享（文本+文件）、歌词视频导出规则（画布/时间轴/布局/编码/22 测试）、远程缓存 LRU 与诊断环治理（22 测试）；**1170 项测试**，验收见 `WinUI-Port-Fill-Verification.md` |
| M4.15 收尾轮 | 完成 | 接线清点（`docs/WinUI-Port-Wiring-TODO.md`）、最终状态定格（`docs/WinUI-Port-Final-Status.md`）；歌词空行过滤接入播放页/全屏歌词（`LyricsFilter` + 设置实时生效）、歌词视频导出 MVP（Core 规则 → WinUI `ILyricVideoExportService` + 歌曲工具入口）、播放队列持久化（服务 + 启动恢复/变化落盘/退出 Flush 已接线）、Yuki 词库 SQLite 源 + 本地兜底回复、歌词空行过滤三处显示路径统一、歌词视频导出 MVP；**1203 项测试**，验收见 `WinUI-Port-Fill-Verification.md` §19 |

### 5.2 M4.3 新增对照

| Android | Windows | 状态 | 对拍 |
| --- | --- | --- | --- |
| `core/ai/AgentService.kt`（工具表 + 轮次编排） | `Data/AI/MusicAgentTools.cs` + `AiAgentFactory.cs` | 已移植（联网/下载/音乐源类工具除外） | `AiToolsTests`：搜索/播放/音量钳制/收藏/歌单/统计/入队/非法 JSON/工厂配置 |
| `ui/chat/ChatScreen.kt`、`ChatViewModel.kt` | `AssistantPage.xaml` + `AssistantViewModel.cs` | 已移植 | 工具步骤折叠/推理增量/思考占位/歌曲卡片/历史分页/停止与半句保留 |
| `core/ai/ChatSession.kt` | `Core/AI/ChatSession.cs` | 已对拍 | `AiAgentTests` 会话状态机（占位、增量、中断） |
| `core/library/LibraryInsightRules.kt` | `Core/Library/LibraryInsightRules.cs` + `LibraryHubPage`「音质分布」卡 | 已对拍 | `LibraryInsightRulesTests` + 实机构建 |
| `di/AiModule.kt`（多模型配置） | 设置子页多配置 + `AppSettings.AiConfigs` | 已移植（Windows 范围） | 构建 + 架构测试（UI 无单测） |

### 5.1 M4.2 新增对照

| Android | Windows | 状态 | 对拍 |
| --- | --- | --- | --- |
| `core/ai/LlmModels.kt`、`ChatRequestBuilder`、`OpenAiResponseParser`、`SseStreamParser` | `Core/AI/LlmModels.cs`、`ChatRequestBuilder.cs`、`OpenAiResponseParser.cs`、`SseStreamParser.cs` | 已对拍 | `AiStreamTests`：SSE 分段/推理增量/finish reason/坏事件/取消 |
| `core/ai/ChatMemoryRules.kt`、`Conversation.kt`、`ChatPaging.kt` | `Core/AI/ChatMemoryRules.cs`、`Conversation.cs`、`ChatPaging.cs` | 已对拍 | `AiRulesTests`：记忆裁剪/抽取/分页边界 |
| `core/ai/AgentService.kt`、`ChatSession.kt`、`ToolValidation.kt`、`LibrarySnapshotRules.kt` | `Core/AI/AgentService.cs`、`ChatSession.cs`、`ToolValidation.cs`、`LibrarySnapshotRules.cs`、`AgentPrompts.cs` | 已对拍 | `AiAgentTests`：工具轮次/校验/会话状态机/命令 |
| `data/ai/*`（OpenAI 兼容客户端、会话/记忆存储） | `Data/AI/OpenAiCompatibleClient.cs`、`SqliteConversationStore.cs`、`JsonAiMemoryStore.cs` | 已移植 | `AiClientTests`/`AiStoreTests`：流式、错误路径、会话与记忆落盘 |
| Android AudioFx（BassBoost/LoudnessEnhancer/Virtualizer/淡入淡出） | `Core/Equalizer/SoundEffectsRules.cs`、`PlaybackFadeRules.cs`、`Data/Audio/*SampleProvider.cs` | 已移植（Windows 近似） | `EqualizerSoundEffectsRulesTests` + `AudioDspTests`：映射曲线/软限幅/环绕能量/淡入淡出单调 |
| `core/netease/SongMatcher.kt`、`NeteasePlaylistLink.kt` | `Core/Netease/SongMatcher.cs`、`NeteasePlaylistLink.cs` | 已对拍 | `SongMatcherTests`/`NeteasePlaylistLinkTests` |
| `core/library/MediaScanRules.kt` | `Core/Library/MediaScanRules.cs` + `FileLibraryScanner.cs` | 已对拍 | `MediaScanRulesTests` + 扫描器离线根目录用例 |
| `core/library/LibraryInsightRules.kt` | `Core/Library/LibraryInsightRules.cs` | 已对拍（算法） | `LibraryInsightRulesTests`（UI 卡片待接） |


