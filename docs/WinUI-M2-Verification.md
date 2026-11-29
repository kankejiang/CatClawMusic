# CatClawMusic Windows · M2 验收记录

> 日期：2026-11-28
> 范围：M2 曲库完整、歌词格式与全屏歌词、听歌统计、音效/均衡器、备份与恢复
> 基线：Android `CatClawMusic.Android`（Kotlin/Compose，core + data + app）

## 结论

M2 通过。Windows 端已形成完整的本地曲库与播放闭环，曲库浏览、歌单、逐字歌词、统计、5 段均衡和备份均有可运行实现；solution 构建 0 警告 0 错误，自动化测试 92/92 通过，MVVM 闸门通过。与 Android 的差异集中在音效范围、备份内容范围和少量历史数据口径，见第 4 节。

## 1. 自动化验收

| 项目 | 命令 | 结果 |
| --- | --- | --- |
| 构建 | `dotnet build CatClawMusic.Windows.slnx -c Debug` | 成功，0 警告，0 错误 |
| 单元/架构测试 | `dotnet test CatClawMusic.Tests -c Debug` | 92/92 通过 |
| MVVM 闸门 | `pwsh tools/mvvm-check.ps1` | `MVVM gate passed: Views → ViewModels → Core.Abstractions, Data implements Core.` |

测试分布（按测试类统计）：

| 测试类 | 数量 | 覆盖 |
| --- | ---: | --- |
| `AmllParserTests` / `KrcParserTests` / `TtmlParserTests` | 3 + 5 + 6 | AMLL、KRC/QRC、TTML 解析与逐字字段 |
| `LrcParserTests` / `LyricsStateTests` / `LyricsEncodingAndLocatorTests` | 7 + 3 + 3 | LRC 合并、定位/逐字填充、编码与侧车文件识别 |
| `PlayStatRulesTests` / `ListeningStatsRulesTests` | 3 + 10 | 时段/日期键、深夜规则、汇总/趋势/连续/环比 |
| `StatsRepositoryTests` | 2 | 真实 SQLite 查询与历史回填 |
| `EqualizerRulesTests` | 8 | 频段、预设插值、mB 转换、gains 编解码 |
| `BackupServiceTests` | 3 | 备份/恢复回环、跨库按标题匹配、空选择拒绝、汇总重算 |
| `RepositoryTests` / `ScannerAndLyricsTests` / `SchemaParityTests` / `SettingsStoreTests` | 5 + 2 + 3 + 3 | 曲库/详情/收藏/最近/歌单、扫描、17 表 schema、设置回环 |
| `PlayQueueTests` / `QueueSnapshotCodecTests` / `SongListRulesTests` | 11 + 3 + 6 | 队列、快照、列表规则 |
| `MvvmArchitectureTests` | 6 | 依赖方向、页面/VM 配对、组合根注册 |

## 2. 实机验收

应用为 WinUI 3 桌面窗口，使用 UIAutomation 定位控件、`CopyFromScreen` 截图；窗口左上角在本次会话为 `(78,78)`。

| 能力 | 操作 | 结果 | 证据 |
| --- | --- | --- | --- |
| 曲库五 Tab | 打开音乐库，切歌曲/专辑/艺人/收藏/最近 | 82 首、收藏 1、五个 Tab 均可用 | `m2-library.png` |
| 歌曲/专辑/艺人详情 | 从曲库点专辑/艺人行、返回 | 详情头与歌曲列表可显示，点播可回曲库 | UIA 点验 |
| 歌单 | 新建、改名、加歌、移除、删除 | 列表/详情/计数同步，空态正常 | UIA 点验 |
| 全屏歌词 | 从正在播放页进入全屏歌词 | 6 行歌词、逐字填充、`00:21 / 00:30`、返回按钮可用 | `m2-full-lyrics.png` |
| 听歌统计 | 统计页切换近 7 天/近 30 天/全部，切换播放次数/时长 | 标题与指标变化；全部时间显示 229 次、6 首、3 分、陪伴 1062 天 | `m2-stats.png` |
| 统计页点歌 | 点击“常听歌曲”第一行 `Sample` | 底部播放条切到 `Sample`，进度 `00:02 / 00:03`，证明列表点击事件已接通播放 | UIA 现场确认 |
| 均衡器 | 开关、预设、5 个滑杆、重置 | 开关生效，`爵士` 预设写入 `EqualizerPreset=jazz`，gains `[0,4,0,-3,-0.83]`，滑杆显示 0/+4/0/-3/-0.8 dB | `m2-settings-eq-jazz.png` |
| 均衡器真实播放 | 开启 EQ 后播放 `Dried Out` 并暂停 | 播放 1 分 23 秒无异常，暂停时进度 01:23/03:44，设置保持 | `m2-library-playing.png` |
| 备份 | 设置页进入备份页，创建备份 | 生成 `backup_20261128_234932.zip`（1.6 KB），列表显示文件与大小 | `m2-backup-created.png` |
| 恢复确认 | 点击恢复 | 弹出“恢复备份”确认框；为避免污染当前库点击取消 | 现场确认 |
| 统计真实落库 | 播放后暂停，再打开统计 | 累计时长从 0 分变为 3 分，证明 `ListeningSessionRecorder` 的会话 flush 与统计查询接通 | `m2-stats.png` |

补充说明：

- 统计页在全部时间范围下显示 229 次、6 首、3 分；常听歌曲为 97/96/33 次，常听歌手为 CatClaw Test 226 次。旧历史数据只回填了 `PlayHistory`，没有 `PlaySession` 时长，因此老记录贡献 0 分，新会话才贡献时长。
- 备份 zip 内为 `backup.json`（UTF-8、camelCase、中文不转义）和 `covers/`；当前库无歌单和艺人封面，因此本机产物只有 `backup.json`。
- 恢复服务在恢复播放记录后会重算 `DailyPlayStat` / `HourlyPlayStat` / `DailySongStat`，避免“恢复成功但统计页不变化”；该行为由 `BackupServiceTests` 覆盖。

## 3. 关键实现落点

| 链路 | Core | Data | WinUI |
| --- | --- | --- | --- |
| 歌词格式 | `Lyrics/AmllParser.cs`、`TtmlParser.cs`、`KrcParser.cs`、`LyricsEncoding.cs` | `Lyrics/LyricsService.cs` | `FullLyricsPage`、`KaraokeTextBlock` |
| 统计 | `Stats/PlayStatRules.cs`、`ListeningStatsRules.cs`、`Abstractions/StatsAbstractions.cs` | `Repositories/StatsRepository.cs`、`ListeningSessionRecorder.cs` | `StatsPage`、`StatsViewModel` |
| 均衡器 | `Equalizer/EqualizerRules.cs`、`Settings/AppSettings.cs`、`Abstractions/PlaybackAbstractions.cs` | `Audio/EqualizerSampleProvider.cs`、`Audio/WasapiPlaybackService.cs` | `SettingsPage`、`SettingsViewModel` |
| 备份 | `Backup/BackupModels.cs`、`Abstractions/BackupAbstraction.cs` | `Backup/BackupService.cs` | `BackupPage`、`BackupViewModel` |

## 4. 与 Android 的已知差异

| 项 | Windows M2 现状 | 后续 |
| --- | --- | --- |
| 音效 | 5 段 peaking EQ（60/250/1k/4k/12k），15 个预设，±12 dB；无低音增强、响度、虚拟环绕、淡入淡出、实时响应曲线 | M4 或音效专项 |
| 备份内容 | 歌单、播放记录、收藏、艺人资料、艺人封面五类；不含设置、AI 配置、聊天、长期记忆 | 跨端备份专项 |
| 备份导入 | 只列出 `%LOCALAPPDATA%\CatClawMusic\Backups`，无文件选择器 | 后续补 |
| 统计历史 | 旧 `PlayHistory` 可回填次数，时长依赖 `PlaySession`，老数据时长为 0 | 数据迁移专项 |
| 全屏歌词长句 | 水平裁切按整段宽度推进，超长折行句的逐字填充不是按行推进；当前页面以单行歌词为主 | 歌词专项 |
| 队列拖动排序 | 未实现 | M3/M4 |

## 5. 证据文件

| 文件 | 内容 |
| --- | --- |
| [`../.workbuddy/screenshots/m2-library.png`](../.workbuddy/screenshots/m2-library.png) | 音乐库 82 首、五 Tab |
| [`../.workbuddy/screenshots/m2-library-playing.png`](../.workbuddy/screenshots/m2-library-playing.png) | 暂停在 `Dried Out` 01:23/03:44 |
| [`../.workbuddy/screenshots/m2-full-lyrics.png`](../.workbuddy/screenshots/m2-full-lyrics.png) | 全屏逐字歌词 |
| [`../.workbuddy/screenshots/m2-stats.png`](../.workbuddy/screenshots/m2-stats.png) | 听歌统计全部时间 |
| [`../.workbuddy/screenshots/m2-settings-eq.png`](../.workbuddy/screenshots/m2-settings-eq.png) | 均衡器关闭/平直初始态 |
| [`../.workbuddy/screenshots/m2-settings-eq-jazz.png`](../.workbuddy/screenshots/m2-settings-eq-jazz.png) | 均衡器开启、爵士预设 |
| [`../.workbuddy/screenshots/m2-backup.png`](../.workbuddy/screenshots/m2-backup.png) | 备份页初始态 |
| [`../.workbuddy/screenshots/m2-backup-created.png`](../.workbuddy/screenshots/m2-backup-created.png) | 创建备份后的列表与恢复按钮 |
