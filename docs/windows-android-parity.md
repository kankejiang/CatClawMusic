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

1. **AI 对话补齐**：语音输入、图片/文件附件、Agent 计划面板（Android `ChatPlusHost.kt`、`AgentToolCards.kt`）；Markdown、TTS、复制/重新生成已完成。
2. **搜索在线/插件源第二批**：在线结果支持续页与歌单/艺人联动；插件源搜索结果（Android SearchScreen 的 sourceFilter）。
2. **独立搜索页**：Android 搜索页支持图片/在线源结果；WinUI 只有本地库结果（无在线/插件源搜索）。
3. **播放页细节对齐**：黑胶唱片、卡拉OK 字效已完成；歌词行渐变/背景动效仍可与 `PlayingParts.kt` 逐项比对。
4. **本地音乐设置细化**：Android `LocalMusicSettingsScreen` 的扫描排除规则、自动扫描等，WinUI 需对齐字段。
5. **分享面板 / 睡眠定时快捷弹层**：Android `ShareOptionsSheet`、`SleepTimerDialog` 在 WinUI 里入口分散，考虑收拢。
6. 悬浮球 / FM 模式：桌面端形态不同，暂不做（FM 已在网易页有入口）。

## 验证方式

- `dotnet build CatClawMusic.Windows.slnx -c Debug` 0 错误；
- `dotnet test CatClawMusic.Tests` 全绿（本轮新增 `SearchHistoryRules` 7 个单测）；
- 应用启动、窗口可交互（实时毛玻璃背景 + 页面转场）。
