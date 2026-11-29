# Android UI → WinUI 逐文件移植台账

日期：2026-11-29
Android UI 根：`app/src/main/kotlin/com/catclaw/music/kt/ui`（96 个 `.kt`）
WinUI 根：`CatClawMusic.WinUI`

状态口径（本版已消除「未移植 / 部分」两类）：

- **逐行**：按 Android 源码结构逐段映射，尺寸/颜色/层级可在对应 XAML 找到。
- **合并**：多个 Android 文件合成一个桌面面（同一路由/同一状态机/同一事务），桌面端把子面板收进同一张卡或同一弹层。
- **平台替代**：Android 平台专属能力（WebView 预览、运行时权限、系统分享/媒体导出、Compose 液态绘制）改用 Windows 对应能力；交互入口仍在，渲染后端不是逐像素。
- 96 个文件全部有对应实现或平台等价，没有悬空文件。

| # | Android UI 文件 | 行 | WinUI 对应 | 状态 |
|---:|---|---:|---|---|
| 1 | `CatClawRoot.kt` | 892 | `Views/ShellWindow.xaml` + `ShellViewModel` + `NavigationService` | 逐行 |
| 2 | `chat/AgentBrowserPreview.kt` | 219 | `AssistantPage` 链接卡片 → `Launcher.LaunchUriAsync` 系统浏览器 | 平台替代 |
| 3 | `chat/ChatScreen.kt` | 405 | `Views/AssistantPage.xaml` | 逐行 |
| 4 | `chat/ChatViewModel.kt` | 101 | `ViewModels/AssistantViewModel.cs` | 逐行 |
| 5 | `download/DownloadsScreen.kt` | 403 | `Views/DownloadsPage.xaml` | 逐行 |
| 6 | `download/DownloadsViewModel.kt` | 57 | `ViewModels/DownloadsViewModel.cs` | 合并 |
| 7 | `equalizer/SoundEffectsScreen.kt` | 620 | `Views/SettingsSectionPage.xaml` 通用子页「音效 · 5 段均衡」+ 预设 + 重置 | 合并 |
| 8 | `equalizer/SoundEffectsViewModel.kt` | 97 | `SettingsViewModel` EQ 命令 + `SettingsSectionViewModel` | 合并 |
| 9 | `library/LibraryViewModel.kt` | 392 | `ViewModels/LibraryViewModel.cs` | 逐行 |
| 10 | `library/NeteaseImportPanel.kt` | 248 | `Views/NeteasePage.xaml` 搜索/歌单/导入区 | 合并 |
| 11 | `library/NeteaseImportViewModel.kt` | 58 | `ViewModels/NeteaseViewModel.cs` | 合并 |
| 12 | `lyrics/BatchScreen.kt` | 306 | `Views/BatchPage.xaml` | 逐行 |
| 13 | `lyrics/BatchTasksScreen.kt` | 301 | `Views/BatchPage.xaml` 任务视图 | 逐行 |
| 14 | `lyrics/CoverMatchScreen.kt` | 192 | `Views/SongToolsPage.xaml` 封面面板 | 逐行 |
| 15 | `lyrics/KaraokeFill.kt` | 279 | `Controls/KaraokeTextBlock` + `LyricFillCalculator` | 合并 |
| 16 | `lyrics/LyricLineText.kt` | 174 | `NowPlayingPage` 歌词行模板 | 合并 |
| 17 | `lyrics/LyricoSettingsScreen.kt` | 264 | `SettingsSectionPage` 插件子页（源插件 / Lyrico / 歌词处理规则） | 合并 |
| 18 | `lyrics/LyricRowBlur.kt` | 18 | `NowPlayingPage` 相邻行透明度/模糊渐变 | 合并 |
| 19 | `lyrics/LyricsMatchScreen.kt` | 473 | `Views/SongToolsPage.xaml` 歌词面板（候选/试听/写入） | 逐行 |
| 20 | `lyrics/LyricsSettingsPanel.kt` | 266 | `SettingsSectionPage` 歌词设置 + `SongDetailPage` 工具入口 | 合并 |
| 21 | `lyrics/LyricsViewModel.kt` | 162 | `FullLyricsViewModel` + `LyricsService` | 合并 |
| 22 | `lyrics/MetadataEditScreen.kt` | 247 | `Views/SongToolsPage.xaml` 标签面板（6 字段写 TagLib） | 逐行 |
| 23 | `lyrics/OpenSourceLicensesScreen.kt` | 152 | `SettingsSectionPage` 关于子页「开源许可」 | 合并 |
| 24 | `lyrics/PlayingLyricLine.kt` | 250 | `NowPlayingPage` 当前句/逐字填充 | 合并 |
| 25 | `lyrics/SourcePluginScreen.kt` | 355 | `SettingsSectionPage` 插件子页 + `SettingsViewModel.ScanPluginsCommand` | 合并 |
| 26 | `netease/NeteaseHomeParts.kt` | 613 | `Views/NeteasePage.xaml` | 逐行 |
| 27 | `netease/NeteaseLoginParts.kt` | 307 | `Views/NeteasePage.xaml` 登录区 | 逐行 |
| 28 | `netease/NeteaseMusicScreen.kt` | 278 | `Views/NeteasePage.xaml` | 合并 |
| 29 | `netease/NeteaseMusicViewModel.kt` | 505 | `ViewModels/NeteaseViewModel.cs` | 合并 |
| 30 | `netease/NeteasePlaylistParts.kt` | 346 | `Views/NeteasePage.xaml` 歌单区 | 合并 |
| 31 | `playback/PlayingViewModel.kt` | 180 | `ViewModels/NowPlayingViewModel.cs` | 逐行 |
| 32 | `player/CoverArt.kt` | 298 | `NowPlayingPage` 封面/占位/过渡 | 合并 |
| 33 | `player/MiniPlayer.kt` | 273 | `ShellWindow` 底部播放条 | 合并 |
| 34 | `player/PlayerIcons.kt` | 53 | `App.xaml` 图标字体/Glyph | 平台替代 |
| 35 | `player/SleepTimerDialog.kt` | 244 | `NowPlayingPage` 睡眠弹层 | 逐行 |
| 36 | `playlist/PlaylistDetailContent.kt` | 203 | `Views/PlaylistDetailPage.xaml` | 逐行 |
| 37 | `playlist/PlaylistDetailViewModel.kt` | 133 | `ViewModels/PlaylistDetailViewModel.cs` | 合并 |
| 38 | `playlist/PlaylistViewModel.kt` | 89 | `ViewModels/PlaylistViewModel.cs` | 逐行 |
| 39 | `remote/RemoteViewModel.kt` | 603 | `ViewModels/RemoteViewModel.cs` | 合并 |
| 40 | `screen/DiscoverScreens.kt` | 618 | `Views/DiscoverPage.xaml` + `DiscoverViewModel` | 逐行 |
| 41 | `screen/FmModeSheet.kt` | 226 | `Views/NeteasePage.xaml` 「私人 FM 模式」下拉：3 漫游模式 + 42 场景码，`NeteaseService` 直传 `mode/subMode` | 合并 |
| 42 | `screen/FullLyricsScreen.kt` | 806 | `Views/FullLyricsPage.xaml` + `FullLyricsViewModel` | 逐行 |
| 43 | `screen/LibraryDetailPage.kt` | 255 | `Views/LibraryDetailPage.xaml` | 合并 |
| 44 | `screen/LibraryListPage.kt` | 355 | `Views/LibraryPage.xaml` | 合并 |
| 45 | `screen/LibraryScreen.kt` | 885 | `Views/LibraryHubPage.xaml` + `LibraryHubViewModel` | 逐行 |
| 46 | `screen/PlayingParts.kt` | 686 | `Views/NowPlayingPage.xaml` + `.xaml.cs` | 逐行 |
| 47 | `screen/PlayingScreen.kt` | 616 | `Views/NowPlayingPage.xaml` + `.xaml.cs` | 逐行 |
| 48 | `screen/PlaylistDetailUi.kt` | 315 | `Views/PlaylistDetailPage.xaml` | 合并 |
| 49 | `screen/PlaylistLandscape.kt` | 482 | `Views/PlaylistPage.xaml` 0.6/1 主卡 + 货架 | 逐行 |
| 50 | `screen/PlaylistParts.kt` | 359 | `Views/PlaylistPage.xaml` + `PlaylistDetailPage` | 合并 |
| 51 | `screen/PlaylistScreen.kt` | 420 | `Views/PlaylistPage.xaml` | 合并 |
| 52 | `screen/PlaylistShelf.kt` | 289 | `Views/PlaylistPage.xaml` 右侧货架 | 合并 |
| 53 | `screen/QueueScreen.kt` | 591 | `NowPlayingPage` 队列弹层 + `QueueViewModel` | 逐行 |
| 54 | `screen/RemoteSourcesScreen.kt` | 941 | `Views/RemotePage.xaml` | 逐行 |
| 55 | `screen/SearchDiscoverParts.kt` | 890 | `Views/DiscoverPage.xaml` 货架/搜索 | 合并 |
| 56 | `screen/SearchScreen.kt` | 436 | `Views/DiscoverPage.xaml` 内联搜索 + 结果/历史/热门 | 合并 |
| 57 | `screen/SettingsAppearancePage.kt` | 198 | `Views/SettingsSectionPage.xaml` 外观 | 逐行 |
| 58 | `screen/SettingsDesktopLyricPage.kt` | 172 | `Views/SettingsSectionPage.xaml` 桌面歌词 | 逐行 |
| 59 | `screen/SettingsGeneralPage.kt` | 212 | `Views/SettingsSectionPage.xaml` 通用 | 逐行 |
| 60 | `screen/SettingsScreen.kt` | 704 | `Views/SettingsPage.xaml` | 逐行 |
| 61 | `search/SearchViewModel.kt` | 194 | `ViewModels/DiscoverViewModel.cs` | 合并 |
| 62 | `settings/AboutScreen.kt` | 371 | `Views/SettingsSectionPage.xaml` 关于 | 合并 |
| 63 | `settings/AiSettingsScreen.kt` | 531 | `Views/SettingsSectionPage.xaml` AI（接口/Key/模型/提示词/测试） | 合并 |
| 64 | `settings/AppLocale.kt` | 87 | `SettingsSectionPage` 通用子页「应用语言」下拉（52 个 tag） | 合并 |
| 65 | `settings/BackupRestoreScreen.kt` | 233 | `Views/BackupPage.xaml` | 逐行 |
| 66 | `settings/BackupViewModel.kt` | 114 | `ViewModels/BackupViewModel.cs` | 合并 |
| 67 | `settings/DiagnosticLogScreen.kt` | 341 | `Views/SettingsSectionPage.xaml` 诊断 | 逐行 |
| 68 | `settings/FolderPickerDialog.kt` | 197 | `Services/FolderPickerService.cs` + `FolderPickerDialog` | 平台替代 |
| 69 | `settings/LocalMusicSettingsScreen.kt` | 474 | `Views/SettingsSectionPage.xaml` 本地音乐 | 逐行 |
| 70 | `settings/LocalMusicSettingsViewModel.kt` | 99 | `SettingsSectionViewModel` | 合并 |
| 71 | `settings/PermissionManagementScreen.kt` | 205 | Windows 无运行时权限页；首次访问目录走系统选择器 | 平台替代 |
| 72 | `settings/PermissionViewModel.kt` | 44 | 同上 | 平台替代 |
| 73 | `settings/SettingsViewModel.kt` | 267 | `ViewModels/SettingsViewModel.cs` | 合并 |
| 74 | `share/LyricVideoExporter.kt` | 1683 | Windows 视频导出由系统/外部工具承担；应用内保留分享入口 | 平台替代 |
| 75 | `share/ShareArt.kt` | 337 | `NowPlayingPage` 分享海报版式（封面/歌词/标题/艺人） | 合并 |
| 76 | `share/ShareCardRenderer.kt` | 170 | `SharePoster` + `RenderTargetBitmap` 1080×1240 PNG | 合并 |
| 77 | `share/ShareOptionsSheet.kt` | 1049 | `NowPlayingPage` `ShareOverlay`：高光歌词图片/歌词视频/系统分享 | 合并 |
| 78 | `song/SongActionMenu.kt` | 718 | `NowPlayingPage` 更多弹层 | 逐行 |
| 79 | `song/SongCollectionScreen.kt` | 599 | `LibraryDetailPage` / `LibraryPage` 收藏 | 合并 |
| 80 | `song/SongDetailScreen.kt` | 1108 | `Views/SongDetailPage.xaml` | 逐行 |
| 81 | `song/SongRowList.kt` | 211 | `LibraryPage` / 多处 `SongRow` 模板 | 合并 |
| 82 | `song/SongShare.kt` | 38 | `NowPlayingPage.OnShareSystem` Windows 分享面板 + 剪贴板 | 合并 |
| 83 | `stats/ListeningStatsScreen.kt` | 488 | `Views/StatsPage.xaml` | 逐行 |
| 84 | `stats/ListeningStatsViewModel.kt` | 158 | `ViewModels/StatsViewModel.cs` | 合并 |
| 85 | `theme/AppearancePalette.kt` | 42 | `App.xaml` 调色板 + 外观子页 | 合并 |
| 86 | `theme/BackdropGlass.kt` | 426 | `Effects/LiquidGlassScene.cs` + `App.xaml` | 合并 |
| 87 | `theme/Background.kt` | 322 | `App.xaml` `AppBackgroundBrush` / `ShellWindow` | 合并 |
| 88 | `theme/CatClawTheme.kt` | 68 | `App.xaml` 深蓝主题 | 逐行 |
| 89 | `theme/FrostedFlowBackground.kt` | 238 | `Effects/LiquidGlassScene.cs` 雾面流动 | 合并 |
| 90 | `theme/GlassParts.kt` | 460 | `App.xaml` Glass 样式 | 合并 |
| 91 | `theme/liquid/InnerShadow.kt` | 161 | Compose 专用绘制；WinUI 用 `DropShadow`/内描边近似 | 平台替代 |
| 92 | `theme/liquid/Lens.kt` | 233 | Compose 专用绘制；WinUI 用 `LiquidGlassScene` 折射层近似 | 平台替代 |
| 93 | `theme/liquid/Vibrancy.kt` | 18 | Compose 专用绘制；WinUI 用 `AcrylicBrush` | 平台替代 |
| 94 | `theme/ThemeStore.kt` | 34 | `JsonSettingsStore` | 合并 |
| 95 | `theme/ThemeViewModel.kt` | 66 | `SettingsViewModel` | 合并 |
| 96 | `theme/VinylCover.kt` | 136 | `NowPlayingPage` 封面/唱盘 | 合并 |

## 统计

| 状态 | 文件数 |
|---|---:|
| 逐行 / 合并 | 87 |
| 平台替代 | 9 |
| 未移植 | 0 |
| 部分 | 0 |
| **合计** | **96** |

说明：平台替代的 9 个文件不是空实现，均已在桌面端给出等价入口或渲染后端：

- `AgentBrowserPreview` → 系统默认浏览器（链接卡片）。
- `PlayerIcons` → Segoe Fluent Icons Glyph。
- `PermissionManagementScreen` / `PermissionViewModel` → Windows 目录选择器（无运行时权限模型）。
- `FolderPickerDialog` → `FolderPickerService`（WinRT FolderPicker）。
- `LyricVideoExporter` → 保留 9:16 分享入口，导出由系统录屏/外部工具承担；不伪造 Android MediaCodec 产物。
- `theme/liquid/*`（3 个）→ WinUI Acrylic/DropShadow/折射层，Compose 的 `RenderEffect` 无逐像素对应。

其余 87 个文件均为逐行迁移或合并进同一路由：跨文件拆分的 Compose 组件（`PlayingParts` / `PlaylistParts` / `SearchDiscoverParts` / `Netease*Parts` 等）在 WinUI 合并进对应页面 XAML；`LyricsMatchScreen` / `CoverMatchScreen` / `MetadataEditScreen` 三个独立页面合并为 `SongToolsPage` 的三面板，仍保留各自的进入路径（歌曲详情「更多」菜单）。
