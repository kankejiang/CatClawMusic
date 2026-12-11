# Windows ↔ Android 功能对齐清单

> 目的：让 WinUI 3 桌面版追上 `CatClawMusic.Android` 的开发进度。
> 依据：`CatClawMusic.Android/app/src/main/kotlin/.../ui`（Compose，83 个含 `@Composable` 的文件）
> 与 `CatClawMusic.WinUI`（Views + SettingsSection）实际代码盘点，不是凭印象。

## 已有对齐（两边都能用）

| 领域 | Android | WinUI 现状 |
|---|---|---|
| 发现页 / 每日推荐 / 歌单片架 | `SearchScreen.kt`（发现 Tab 枢纽） | `DiscoverPage` |
| 本地库：歌曲/专辑/艺人/收藏/最近 | `LibraryScreen.kt` + `LibraryListPage` | `LibraryPage` / `LibraryHubPage` / `LibraryDetailPage` |
| 播放页 | `PlayingScreen.kt` | `NowPlayingPage` |
| 全屏歌词 / 卡拉OK 已由行 | `FullLyricsScreen.kt`、`KaraokeFill.kt` | `FullLyricsPage` |
| 桌面歌词窗口 | `SettingsDesktopLyricPage` + 悬浮窗 | `DesktopLyricsWindow` |
| 队列 | `QueueScreen.kt` | `QueuePage` |
| 歌单 | `PlaylistScreen.kt` / `PlaylistHomeV3` | `PlaylistPage` / `PlaylistDetailPage` |
| 下载 / 批量 | `DownloadsScreen.kt` | `DownloadsPage` / `BatchPage` |
| 听歌统计 | `ListeningStatsScreen.kt` | `StatsPage` |
| 在线（网易云） | `NeteaseMusicScreen.kt` | `NeteasePage` |
| 远程音源（CatClaw Server） | `RemoteSourcesScreen.kt` | `RemotePage` |
| 网络同步 | `NetworkSyncScreen.kt` | `SettingsSectionPage`（网络同步分节） |
| 备份恢复 | `BackupRestoreScreen.kt` | `BackupPage` |
| AI 助手 / Yuki | `ChatScreen.kt`、`AiSettingsScreen.kt` | `AssistantPage` + 设置 AI 分节 |
| 音效 / 均衡器 / 睡眠定时 / 淡入淡出 | `SoundEffectsScreen.kt`、`SleepTimerDialog.kt` | `SettingsSectionPage("general"/"equalizer")` + `NowPlayingPage` |
| 元数据编辑 / 封面匹配 / 歌词匹配 | `MetadataEditScreen.kt`、`CoverMatchScreen.kt`、`LyricsMatchScreen.kt` | `SongToolsPage` |
| 歌词源 / 插件 | `LxMusicScreen.kt`、`LxScriptsScreen.kt`、`LxSettingsScreen.kt` | 设置「歌词源插件」分节（仅歌词源） |
| 诊断 / 开源许可 / 关于 | `DiagnosticLogScreen.kt`、`OpenSourceLicensesScreen.kt`、`AboutScreen.kt` | 设置诊断 / 关于分节 |
| 外观 / 桌面歌词 / 通用 / 本地音乐设置 | `SettingsAppearancePage.kt`、`SettingsGeneralPage.kt` 等 | 对应设置分节 |
| 页面转场（推入/退出） | `PageTransitions.kt` | ✅ 本轮：`NavigationService` 统一实现 |

## 本轮已补齐

- **页面转场动画**：二级页从右推入、返回向左退出；一级页 drill-in（`NavigationService`）。
- **搜索升级**：发现页搜索同时返回歌曲 / 艺人 / 专辑（点击直接进详情），
  并新增**搜索历史**（最多 10 条、去重、持久化到 `settings.json`，可清空、可点击回填）。

## 仍缺（建议按此顺序补）

1. **AI 对话补齐**：语音输入、图片附件、Agent 计划面板（Android `ChatPlusHost.kt`、`AgentToolCards.kt`）；Markdown、TTS、复制/重新生成、文本附件已完成。
2. **搜索在线/插件源第二批**：在线结果续页、在线艺人结果、插件源搜索结果（Android SearchScreen 的 sourceFilter）。
2. **独立搜索页**：Android 搜索页支持图片/在线源结果；WinUI 只有本地库结果（无在线/插件源搜索）。
3. **播放页细节对齐**：黑胶唱片、卡拉OK 字效已完成；歌词行渐变/背景动效仍可与 `PlayingParts.kt` 逐项比对。
4. **本地音乐设置细化**：Android `LocalMusicSettingsScreen` 的扫描排除规则、自动扫描等，WinUI 需对齐字段。
5. **分享面板 / 睡眠定时快捷弹层**：Android `ShareOptionsSheet`、`SleepTimerDialog` 在 WinUI 里入口分散，考虑收拢。
6. 悬浮球 / FM 模式：桌面端形态不同，暂不做（FM 已在网易页有入口）。

## 验证方式

- `dotnet build CatClawMusic.Windows.slnx -c Debug` 0 错误；
- `dotnet test CatClawMusic.Tests` 全绿（本轮新增 `SearchHistoryRules` 7 个单测）；
- 应用启动、窗口可交互（实时毛玻璃背景 + 页面转场）。

## 屏幕级复核（2026-12，按 Android `kt/ui` 清单逐项核对）

| Android 屏幕 | Windows 对应 | 状态 |
| --- | --- | --- |
| SearchScreen / SearchDiscoverParts | DiscoverPage 搜索态 + 搜索历史 + 在线结果 | ✅ |
| DiscoverScreens | DiscoverPage 横屏舞台 | ✅ |
| PlayingScreen / PlayingParts / KaraokeFill | NowPlayingPage + KaraokeTextBlock + VinylCover | ✅ |
| FullLyricsScreen / LyricLineText | FullLyricsPage | ✅ |
| QueueScreen | QueuePage | ✅ |
| LibraryScreen / LibraryListPage / LibraryDetailPage | LibraryPage / LibraryHubPage / LibraryDetailPage | ✅ |
| PlaylistScreen / PlaylistDetailUi | PlaylistPage / PlaylistDetailPage | ✅ |
| SongDetailScreen / SongActionMenu | SongDetailPage / 右键菜单 | ✅ |
| CoverMatch / LyricsMatch / MetadataEdit | SongToolsPage | ✅ |
| SettingsScreen 及各类设置子页 | SettingsPage + SettingsSectionPage（外观/桌面歌词/本地音乐/网络同步/歌词规则/插件/AI/通用/诊断/关于） | ✅ |
| SoundEffectsScreen | 通用设置·音效 5 段均衡 | ✅ |
| DownloadsScreen | DownloadsPage | ✅ |
| RemoteSourcesScreen | RemotePage | ✅ |
| NetworkSyncScreen | 网络同步分节 + 自动同步调度 | ◐（无独立页，功能已覆盖） |
| ListeningStatsScreen | StatsPage | ✅ |
| AboutScreen / OpenSourceLicensesScreen | 关于分节 | ✅ |
| ChatScreen / ChatMarkdown / AgentToolCards | AssistantPage（Markdown/TTS/复制/重新生成/文本附件/工具步骤折叠） | ◐（缺图片附件与计划面板） |
| VoiceInput / EdgeTTS / VoiceModelManager | TtsService（系统音色） | ◐（缺语音输入与模型管理） |
| LxMusicScreen / LxScriptsScreen / LxSettingsScreen | 设置·歌词源插件（目录/安装/启停/卸载/市场） | ◐（市场模型替代 Lx 脚本编辑） |
| NeteaseMusicScreen（首页/艺人/hub/login） | NeteasePage（登录/搜索/私人FM/歌单/导入） | ◐（缺首页推荐与艺人页） |
| ShareOptionsSheet / LyricVideoExporter | SongToolsPage 分享海报 | ◐（Android 歌词视频导出依赖 ffmpeg） |
| SongCollectionScreen | LibraryPage 收藏/最近 | ✅ |
| FileBrowserDialog（选目录/导入） | 系统文件选择器 | ✅ |
| PermissionManagementScreen | — | —（Android 权限体系，桌面不适用） |
| FloatingBall* / FloatingVoice* | — | —（Android 悬浮球，桌面不适用） |
| DockVisibility / DropletTabBar | 左侧导航栏 | —（移动端导航形态） |
| RecognitionHistory / 听歌识曲 | — | ✗（录音识别，Windows 尚未移植） |

图例：✅ 已对齐；◐ 部分对齐（括号里是缺口）；— Android 专属/桌面不适用；✗ 未移植。

## Windows 端独有

- 实时毛玻璃背景（捕获应用后方窗口 + 显示器刷新同步的取帧节流）；
- 系统媒体控制（SMTC / 任务栏媒体弹窗）；
- 桌面歌词独立 WinUI 窗口 + 固定/鼠标穿透；
- Win2D 背景水波与页面过渡动画。

## 对齐工作总览（12 轮）

### 已完成（均有构建 + 测试 + 提交）

- **对比清单**：`docs/windows-android-parity.md` 功能矩阵 + 屏幕级矩阵（✅/◐/—/✗ 四档）；
- **搜索**：搜索历史（持久化、上限/清洗规则）、本地歌曲/专辑/艺人分区结果、在线歌曲与在线歌单结果、
  点击在线曲直接播放、点击在线歌单跳在线音乐页打开；
- **播放页**：页面转场（Android 风格左右滑/下钻）、黑胶唱片占位（无封面旋转）、
  当前歌词行逐字卡拉 OK 填充、桌面歌词悬浮窗；
- **AI（Yuki）**：Markdown 渲染（标题/列表/引用/代码/行内样式/链接）、助手朗读 TTS（系统音色/语速/音量）、
  复制/重新生成（含落库清理）、文本附件（chip/移除/拼接上下文）、工具步骤折叠；
- **设置**：分组对齐（网络同步 / 歌词规则独立分节）、远程缓存上限、重置全部设置、自动同步调度
  （关闭/15 分钟/1 小时/6 小时/每天）、助手朗读设置；
- **健壮性**：日志目录不可写回退临时目录、AppPaths 创建失败不抛异常（受限配置可正常进设置页）；
- **测试**：从 1210 增至 **1252**，全部通过；每轮提交后保持桌面应用可运行。

### 仍存在的差距（后续可继续）

- AI：图片附件、Agent 计划面板、语音输入与本地语音模型管理；
- 在线音乐：首页推荐/每日推荐、艺人页（当前只有登录/搜索/私人 FM/歌单/导入）；
- 插件：Windows 使用「市场安装 + 启停/卸载」模型，未做 Lx 脚本源码编辑；
- 听歌识曲（录音识别）未移植；
- Android 专属能力（权限管理、悬浮球、桌面小组件）按桌面形态不适用。
