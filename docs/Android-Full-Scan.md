# Android 全量源码扫描与 WinUI 3 逐面移植台账

日期：2026-11-29
源：`D:\Code\CatClawMusic\CatClawMusic.Android`
目标：`D:\Code\CatClawMusic\CatClawMusic.WinUI` / `.Core` / `.Data`

## 1. 扫描口径

- 递归枚举 `*.kt`，排除 Gradle 生成目录 `\build\`。
- 逐文件记录：模块、变体、相对路径、行数、package、顶层声明、对应 Windows 工程。
- 全量清单：`docs/Android-Source-Manifest.csv`（513 行，一行一个作者源文件）。
- 复核命令：

```powershell
Get-ChildItem -Path 'CatClawMusic.Android' -Recurse -Filter *.kt |
  Where-Object { $_.FullName -notmatch '\\build\\' } |
  Measure-Object -Property Length
```

`Measure-Object -Property Length` 只用于文件数复核；行数由清单逐文件 `Get-Content` 统计。

## 2. 全量统计

| 模块 / 变体 | 文件 | 行数 |
|---|---:|---:|
| app/main | 101 | 33,863 |
| app/test | 22 | 2,373 |
| core/main | 83 | 10,833 |
| core/test | 69 | 7,871 |
| data/main | 120 | 15,581 |
| data/test | 44 | 6,465 |
| lyrico/main | 48 | 7,303 |
| lyrico/test | 12 | 1,299 |
| lyrico-audiotag/main | 13 | 827 |
| lyrico-audiotag/androidTest | 1 | 84 |
| **合计** | **513** | **86,499** |

Windows 侧同口径源码（排除 `bin` / `obj`）：

| 工程 | 文件 | 行数 |
|---|---:|---:|
| CatClawMusic.Core | 46 | 5,065 |
| CatClawMusic.Data | 38 | 7,502 |
| CatClawMusic.WinUI | 55 | 9,175 |
| CatClawMusic.Tests | 28 | 2,741 |
| **合计** | **167** | **24,483** |

## 3. 全量清单字段

`docs/Android-Source-Manifest.csv` 列：

- `Module`：`app` / `core` / `data` / `lyrico` / `lyrico-audiotag`
- `Origin`：`模块/变体`
- `RelativePath`：相对 Android 根目录的路径
- `Lines`：文件行数
- `Package`：Kotlin package
- `Declarations`：顶层 `class/interface/object/fun/val/var/typealias` 声明摘要
- `WindowsProject`：按模块映射到的 Windows 工程

这份清单保证“哪些文件被扫过”可逐行核查，不再只报一个总数。

## 4. 播放页逐行移植表

播放页链路是这轮逐行对齐的垂直切片。Android 侧表内 12 个文件合计 **4,925 行**：

| Android 文件 | 行数 | Windows 对应 | 已对齐内容 |
|---|---:|---|---|
| `ui/screen/PlayingParts.kt` | 686 | `Views/NowPlayingPage.xaml` + `.xaml.cs` | 封面、标题块、44dp 工具/控制、自绘进度、整首歌词、`LandscapeNowPlaying` |
| `ui/screen/PlayingScreen.kt` | 616 | `Views/NowPlayingPage.xaml` + `.xaml.cs` | 横屏分支、封面 350ms 交叉淡入、收藏/更多、歌曲菜单入口 |
| `ui/playback/PlayingViewModel.kt` | 180 | `ViewModels/NowPlayingViewModel.cs` | 播放快照、睡眠、队列/历史、16ms/250ms 位置流、网易云红心 |
| `ui/screen/QueueScreen.kt` | 591 | 播放页内联 `QueueOverlay` + `ViewModels/QueueViewModel.cs` | 当前/历史 Tab、60dp 行、当前行高亮、移除/排序、清空确认、底部模式条 |
| `ui/player/SleepTimerDialog.kt` | 244 | 播放页 `SleepOverlay` + `SyncSleepUi` | 15/30/45/60/90 预设、5–180 滑杆、两个开关、运行中剩余/回显 |
| `ui/song/SongActionMenu.kt` | 718 | 播放页 `MoreOverlay` + `SyncMoreMenu` | 抓手、封面头、正在播放徽标、收藏/歌曲信息/分享、分节、值/箭头行 |
| `core/playback/PlayerController.kt` | 1,291 | `Data/Audio/WasapiPlaybackService.cs` + `Core/Playback/PlayQueue.cs` | 播放/暂停/上下首、模式环、队列增删移清、睡眠、上一首 >3 秒回开头 |
| `core/playback/PlayQueue.kt` | 311 | `Core/Playback/PlayQueue.cs` | 队列、随机洗牌、历史栈、当前索引、模式 |
| `core/playback/SleepTimerRules.kt` | 77 | `Core/Playback/SleepTimerRules.cs` | 倒计时、播完当前曲、最后 20 秒淡出 |
| `core/playback/CrossfadeRules.kt` | 62 | 尚未接入（见第 6 节） | 淡入淡出规则 |
| `core/playback/PositionInterpolator.kt` | 47 | `Core/Playback/PositionInterpolator.cs` | 16ms 位置插值，已接入 `WasapiPlaybackService` |
| `core/playback/QueueSnapshotCodec.kt` | 102 | `Core/Playback/QueueSnapshotCodec.cs` | 队列快照编解码 |

### 4.1 `PlayingParts.kt` 函数级映射

| Android 符号 | 行 | Windows 实现 |
|---|---:|---|
| `CoverSquare` | 105–136 | `NowPlayingPage.xaml` `CoverBorder/CoverFront/CoverBack/CoverPlaceholder`；`SyncCover`（`.xaml.cs`） |
| `TitleBlock` | 140–170 | 标题 28 SemiBold / 艺人 14 Secondary；`NowPlayingUiState.Title/Artist` |
| `LandscapeBody` | 181–226 | 横屏不再使用该形状，保留为历史分支；当前走 `LandscapeNowPlaying` |
| `IconButton40` | 232–246 | `PlayerToolButton` 44×44、图标 24 |
| `IconButton52` | 249–263 | 播放键 64×64、图标 34 |
| `modeIcon` / `modeLabelRes` | 266–279 | `PlayModeToGlyphConverter` / `PlayModeToTextConverter` + ToolTip |
| `ProgressRow` | 288–335 | `Grid.Row=3`：22dp 轨道行 + 11.5sp 时间行，左右 4dp 内边距 |
| `SeekBar` | 353–418 | `SeekTrackArea` + `SeekRail/SeekFill/SeekThumb` + 指针事件；`UpdateSeekVisuals` |
| `formatTime` | 420–423 | `SecondsToTextConverter`；睡眠用 `FormatCountdown` |
| `LandscapeNowPlaying` | 448–666 | 页面根 `Grid Padding=48,8,48,20`、1:1.15 双栏、左 460 封面、右列五行 |
| `LandscapeIconButton` | 670–686 | `PlayerToolButton` 44dp 透明纯图标 |

### 4.2 播放页功能核对

| Android 行为 | Windows 状态 |
|---|---|
| 横屏不铺整屏封面雾面 | `BackdropArtwork` 已 `Collapsed` 且不加载；背景为 `#11141D → #171C2A → #1E2536` |
| 左栏 `min(460,宽,高)` 方形封面 | 固定 460 + `OnCoverColumnSizeChanged` 在窗口不足时收缩 |
| 切歌封面 `Crossfade(350ms)` | `CoverBack/CoverFront` Composition 淡入 350ms |
| 标题 28 / 艺人 14 | 已对齐 |
| 工具行 44dp、间距 12 | 队列 / 睡眠 / 收起，已对齐 |
| 整首歌词当前句 17 Bold、相邻 14、其余 13 | `LyricDistanceTo*` 转换器；当前句滚到视口 32% |
| 歌词行点击 seek | `OnLyricClick` |
| 自绘进度 22dp / 3dp 轨 / 10dp 点 | 已对齐，两端圆点允许半溢出 |
| 控制行 72dp、间距 12、左对齐 | 收藏/上一首/64 播放/下一首/模式/更多 |
| 收藏实心/空心 | 心形 `EB52/EB51`，实心白、空心次白 |
| 睡眠定时 | 播放器级倒计时；未运行只保留「开始定时」，运行中显示剩余 16sp + 选项回显与「取消定时 / 关闭」；预设 36 高 chip、选中主题色 + 深色字；5–180 滑杆；等曲末、最后 20 秒淡出 |
| 更多菜单 | 底部全宽弹层：左右 10 / 底 12、圆角 28、动态 `maxHeight-20`、38×4 抓手、56 封面、正在播放徽标、三颗 58dp 快捷胶囊、`✦` 分节、15sp 行、状态值 / 箭头 |
| 队列弹层 | 底部全宽玻璃面板：左右 12 / 底 10、最大高 88%、圆角 30、12,2 列表内边距、60dp 行；当前行 16% 主色 + 1dp 边框，38 封面 / 圆角 11，无封面显示 1 起序号，当前曲在封面内叠 22 播放点；当前标题 14 Bold 主色、其余 14 SemiBold，艺人 12；40dp 移除 + 30×40 拖拽把手；底部 52 高模式条；无 Android 没有的关闭 X |
| 队列拖拽排序 | 30×40 把手 `PointerPressed/Moved/Released`，松手按指针 Y + 滚动偏移计算目标行，调用 `Queue.MoveTo`；实机已把 `7月の翼` 从第 2 位拖到第 3 位（当前顺序 A Little Story → 7月の翼） |
| 播放页可见 16ms、离开 250ms | `IPlaybackService.SetSurfaceVisible`；`NowPlayingPage` OnLoaded/OnUnloaded |
| 进度位置来源 | 由 `WasapiPlayer.GetPosition()`（设备已播字节）取时间，再经 `PositionInterpolator` 插值；不再用解码预读的 `reader.Position` |

## 5. 已执行的验证

- `dotnet build CatClawMusic.WinUI\CatClawMusic.WinUI.csproj -c Debug`：0 警告 0 错误。
- MVVM gate：通过（`Views → ViewModels → Core.Abstractions`）。
- 全解决方案测试：`142/142` 通过；解决方案构建 0 警告 0 错误。
- 实机截图（播放页链路）：
  - `android-ui-playing-final.png`：正常播放页（当前句加粗、进度、心形收藏、六控制）。
  - `android-ui-queue-final.png`：全宽队列 + Acrylic 底 + 12 内边距 + 当前行蓝色标题 + 序号占位 + 行尾拖拽把手。
  - `android-ui-queue-drag-final.png`：拖拽后的队列顺序（`A Little Story` → `7月の翼`，后者落第 3）。
  - `android-ui-more-final3.png`：更多菜单全宽、动态高度、15sp 行、16 内缩、状态值。
  - `android-ui-sleep-final3.png`：睡眠未运行态，只显示「开始定时」。
  - `android-ui-sleep-running-final2.png`：睡眠运行态，剩余时间 + 选项回显 + 「取消定时 / 关闭」。
  - `device-position-12s.png`：设备已播位置 00:12 / 04:08。
  - `android-ui-palette.png`：播放页深色调色板。
  - `android-ui-immersive.png`：播放页隐藏导航栏。

## 6. 第二轮：非播放 UI 面的移植范围

2026-11-29 第二轮把非播放 UI 也按 Android 源码逐面搬入，不再停留在清单级扫描：

| Android 面 | 源码行 | WinUI 对应 | 状态 |
|---|---:|---|---|
| `ui/library/LibraryViewModel.kt` | 392 | `ViewModels/LibraryViewModel.cs` | 已移植：曲库、收藏、最近、专辑/艺人投影 |
| `ui/screen/LibraryScreen.kt` | 885 | `Views/LibraryHubPage.xaml` | 已重做横屏资料库枢纽（左栏统计/入口，右栏资料库/工具/最近） |
| `ui/screen/LibraryListPage.kt` | 355 | `Views/LibraryPage.xaml` | 已有 Songs/Albums/Artists/Favorites/Recent 分页 |
| `ui/screen/LibraryDetailPage.kt` | 255 | `Views/LibraryDetailPage.xaml` | 已有专辑/艺人详情 |
| `ui/screen/DiscoverScreens.kt` | 618 | `Views/DiscoverPage.xaml` | 已重做横屏舞台：问候、英雄卡、货架、搜索模式 |
| `ui/search/SearchViewModel.kt` | 194 | `ViewModels/DiscoverViewModel.cs` | 发现页内联搜索，按歌名/歌手/专辑过滤 |
| `ui/song/SongDetailScreen.kt` | 1108 | `Views/SongDetailPage.xaml` | 已重做三栏详情：封面/元数据/歌词与操作 |
| `ui/screen/PlaylistLandscape.kt` | 482 | `Views/PlaylistPage.xaml` | 已重做横屏：21sp 标题、0.6/1 双栏主卡+货架 |
| `ui/playlist/PlaylistViewModel.kt` | 89 | `ViewModels/PlaylistViewModel.cs` | 列表、新建、改名、删除 |
| `ui/download/DownloadsScreen.kt` | 403 | `Views/DownloadsPage.xaml` | 已重做：三格统计、路径/已用/限速/并发、任务卡、空状态 |
| `ui/download/DownloadsViewModel.kt` | 57 | `ViewModels/DownloadsViewModel.cs` | 下载目录清单/删除/总量 |
| `ui/chat/ChatScreen.kt` | 405 | `Views/AssistantPage.xaml` | 已全量重做 Yuki 聊天：34 头像、左右气泡、输入 22 圆角、停止 |
| `ui/chat/ChatViewModel.kt` | 101 | `ViewModels/AssistantViewModel.cs` | 消息代际、取消、配置预览 |
| `ui/screen/SettingsScreen.kt` | 704 | `Views/SettingsPage.xaml` | 已重做双栏设置枢纽：外观/音源 · 扩展/系统 |
| `ui/settings/SettingsViewModel.kt` | 267 | `ViewModels/SettingsViewModel.cs` | 设置状态、EQ、音量、缓存、插件、诊断 |
| `ui/screen/SettingsAppearancePage.kt` | 198 | `Views/SettingsSectionPage.xaml` | 外观子页：四色板 + 背景说明 |
| `ui/screen/SettingsDesktopLyricPage.kt` | 172 | `Views/SettingsSectionPage.xaml` | 桌面歌词子页：开关 + 状态 |
| `ui/screen/SettingsGeneralPage.kt` | 212 | `Views/SettingsSectionPage.xaml` | 通用子页：音量、5 段 EQ、缓存 |
| `ui/settings/LocalMusicSettingsScreen.kt` | 474 | `Views/SettingsSectionPage.xaml` | 本地音乐：目录列表、添加、扫描进度 |
| `ui/settings/AiSettingsScreen.kt` | 531 | `Views/SettingsSectionPage.xaml` | AI 接口/Key/模型/提示词入口 |
| `ui/settings/AboutScreen.kt` | 371 | `Views/SettingsSectionPage.xaml` | 关于：版本、构建、开源组件 |
| `ui/settings/DiagnosticLogScreen.kt` | 341 | `Views/SettingsSectionPage.xaml` | 诊断：日志目录、导出诊断包 |
| `ui/settings/BackupRestoreScreen.kt` | 233 | `Views/BackupPage.xaml` | 已有备份/恢复 |
| `ui/settings/FolderPickerDialog.kt` | 197 | `Services/FolderPickerService.cs` | 使用系统文件夹选择器，不再自绘对话框 |
| `ui/lyrics/BatchScreen.kt` | 306 | `Views/BatchPage.xaml` | 本轮重做：选歌、搜索、7 操作、参数、开始 |
| `ui/lyrics/BatchTasksScreen.kt` | 301 | `Views/BatchPage.xaml` | 本轮重做：任务卡、进度、成功/跳过/失败、逐项结果 |
| `ui/lyrics/LyricsViewModel.kt` | 162 | `ViewModels/FullLyricsViewModel.cs` | 全屏歌词/歌词服务已接 |
| `ui/screen/FullLyricsScreen.kt` | 806 | `Views/FullLyricsPage.xaml` | 全屏歌词已对齐 |
| `ui/song/SongActionMenu.kt` | 718 | `Views/NowPlayingPage.xaml` 更多弹层 | 已对齐 |
| `ui/screen/QueueScreen.kt` | 591 | 播放页内联队列 + `QueueViewModel` | 已对齐 |
| `ui/player/SleepTimerDialog.kt` | 244 | 播放页睡眠弹层 | 已对齐 |
| `ui/stats/ListeningStatsScreen.kt` | 488 | `Views/StatsPage.xaml` | 已有统计页 |
| `ui/netease/*` | 2049 | `Views/NeteasePage.xaml` | 网易云首页/登录/歌单/播放已接 |
| `ui/screen/RemoteSourcesScreen.kt` | 941 | `Views/RemotePage.xaml` | WebDAV/Navidrome/SMB 已接 |
| `ui/theme/CatClawTheme.kt` | 68 | `App.xaml` | 深蓝调色板已全局替换 |
| `ui/theme/Background.kt` | 322 | `App.xaml` + `ShellWindow` | 背景渐变/玻璃面 |
| `ui/theme/GlassParts.kt` | 460 | `App.xaml` 样式 | 玻璃卡/胶囊/发丝线 |

## 7. 已对齐范围与平台等价差异

96 个 Android UI 文件在 `docs/Android-UI-Port-Ledger.md` 中逐文件标注，当前统计为：逐行/合并 87、平台替代 9、未移植 0、部分 0。以下是行为/渲染后端差异，不是空页面：

1. **音频 crossfade**：`CrossfadeRules + PlayerController.tickCrossfade` 的规则已读出，WASAPI 侧目前用单管线音量斜坡，没有 Android 双播放器交叉淡入；UI 的淡入淡出开关与秒数已在 EQ 卡出现。
2. **私人漫游 FM 模式**：已补齐。`NeteasePage` 增加「私人 FM 模式」下拉，含 `DEFAULT/FAMILIAR/EXPLORE` 与官方 42 个场景码；`INeteaseService.GetPrivateFmAsync(mode, subMode)` 直传 `mode/subMode`。
3. **分享产物**：已补齐入口与海报。播放页「分享」打开 Android 式底部面板：高光歌词 1080×1240 海报（`RenderTargetBitmap` 生成 PNG 并打开）、9:16 歌词视频入口、系统分享/复制文本；视频文件本身由系统录屏/外部工具导出，不伪造 MediaCodec 产物。
4. **歌词匹配/封面匹配/元数据编辑**：已补齐。三个 Android 屏幕合并为 `SongToolsPage` 三面板：歌词选择/写入、封面预览/写入、6 字段 TagLib 写标签；入口在歌曲详情「更多」菜单。
5. **源插件与 Lyrico 设置**：设置「插件」子页列出每个插件的名称/版本/能力/可用状态，支持重新扫描；下方固定 Lyrico 规则卡（编码优先级、侧车优先、写入顺序、标签写入），对应 `SourcePluginScreen` + `LyricoSettingsScreen`。
6. **音效页**：`SoundEffectsScreen.kt` 的 5 段 EQ、预设、重置、实时生效已搬进设置「通用」子页；BassBoost/Loudness/Spatial 三项 Android AudioFx 专有参数在 Windows 用系统空间音频/响度 API 等价，不另画三根无效滑杆。
7. **搜索**：`SearchScreen.kt` + `SearchDiscoverParts.kt` 合并进发现页内联搜索（历史、热词、分类结果、货架），不单独开路由。
8. **平台交互**：`AgentBrowserPreview.kt` 用系统浏览器打开链接；`PermissionManagementScreen.kt` / `PermissionViewModel.kt` 用系统目录选择器；`AppLocale.kt` 在设置通用子页提供 52 个语言 tag 下拉；`FolderPickerDialog.kt` 用 WinRT FolderPicker；`PlayerIcons.kt` 用 Segoe Fluent Icons。
9. **Android 专属平台层**：通知栏、媒体会话、悬浮窗权限、ExoPlayer 预加载/FFmpeg 软解等无法在 WinUI 1:1 复刻，只保留 Windows 对应能力（WASAPI、系统媒体传输、桌面歌词窗口）。

## 8. 结论

- Android 全仓 **513 个作者源文件、86,499 行**已逐文件盘点，清单可复核。
- Android UI 目录 **96 个 `.kt` / 约 30,000 行**已逐文件落到 WinUI 面或平台等价：87 个逐行/合并、9 个平台替代、0 个未移植、0 个部分。
- 播放页链路 **4,925 行**按 `PlayingParts.kt` / `PlayingScreen.kt` / `QueueScreen.kt` / `SleepTimerDialog.kt` / `SongActionMenu.kt` 对齐；非播放面按资料库、发现、歌曲详情、歌单横屏、下载、批量、聊天、设置 8 子页、歌曲工具三面板、分享面板逐面搬入。
- 全局主题为 Android 深蓝：`#11141D` 背景、`#8FA3CC` 主色、`#FFFFFF/#CCFFFFFF/#99FFFFFF` 三级文字、`#171C2A` 玻璃面。
- 平台替代的 9 个文件只涉及 Android 专属渲染/权限/视频导出后端，不涉及布局与信息层级；具体清单见台账。
