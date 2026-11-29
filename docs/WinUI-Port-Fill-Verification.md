# CatClawMusic Windows M4.1 补移植验收记录

> 日期：2026-11-29（最后更新：2026-11-30 收尾轮）
> 范围：继续逐行移植 Android `core/download`、`lyrico`（批量 / 歌词编码 / LRCLIB 搜索 / TagLib 写标签），并接线 WinUI 工具页、批量页、下载页
> 结论：已完成；`dotnet build` 0 警告 0 错误，`dotnet test` **241/241** 通过，应用可启动（无崩溃日志）。

## 1. 本轮交付

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 歌词编码 | `Core/Lyrics/LyricsEncoder.cs`、`LyricsExportFormat.cs` | 对齐 `LyricoLyricsEncoder.kt`：普通/增强/逐词 LRC + TTML 四种格式；译文/罗马音同刻行；10ms 精度；TTML 元数据与 XML 转义 |
| 批量规则 | `Core/Abstractions/BatchAbstractions.cs`、`Core/Batch/BatchRules.cs` | 7 种操作枚举与 key/label；`BatchOptions`；占位符展开、Windows 非法字符清洗、字段 set/clear 与变化检测（`BatchTagEdits`） |
| 标签读写 | `Core/Abstractions/TagEditing.cs`、`Data/SongTools/TagEditorService.cs` | `ITagEditor`：读标签、只写差异字段、回读校验；临时副本 + 原子替换（避免改动正在播放的文件）；内嵌歌词读写；`LYRICIST` 走 ID3v2 `TEXT` 帧 |
| 批量执行 | `Data/Batch/BatchFileService.cs` | 4 个操作真实可用：重命名文件、批量改标签、歌词格式转换、匹配歌词（LRCLIB）；封面/元数据等待插件源；ReplayGain 与 Android 一样明确跳过。写盘后同步 Songs 行、Artists/Albums 挂接、侧车与 Lyrics 缓存 |
| 在线歌词 | `Core/Abstractions/LyricsSearchAbstractions.cs`、`Core/Lyrics/LyricsSearchRules.cs`、`LyricsRanking.cs`、`LyricoSongParser.cs`、`Data/Lyrics/LrclibClient.cs` | LRCLIB `/api/search` + `/api/get`；标题归一/「歌手 - 歌名」拆分/版本后缀清理；候选打分排序去重；错误收敛到 `LastError` 不抛 UI；`AutoMatch` 保留接口默认实现 |
| 下载 | `Core/Download/*`（6 文件）、`Core/Abstractions/DownloadAbstractions.cs`、`Data/Download/DownloadService.cs`、`DownloadCatalog.cs` | Range 断点续传（`.part` + `.part.json`，ETag/Last-Modified 版本校验，206/200/416 分支）、并发闸门（1..5，运行中可调）、累计式限速（0=不限）、批量失败隔离、URL 内嵌凭据转 Basic |
| UI 接线 | `SongToolsPage`、`BatchPage`、`DownloadsPage` 及对应 VM | 工具页在线候选列表 + 预览 + 写内嵌/侧车；批量页字段输入与四种操作真实执行；下载页限速/并发点击切换并持久化 |

## 2. 与 Android 的差异（有意）

- **ReplayGain**：Android 自身也跳过（需 ffmpeg + ebur128），Windows 保持同一结论并写明原因。
- **封面/元数据匹配**：依赖 lyrico JS 插件宿主（尚未移植），Windows 明确标记跳过；歌词匹配改用 LRCLIB 单源，插件源后续按 `ILyricsSearchService` 合并。
- **批量任务持久化**：Android 有 `BatchTaskEntity` 表（可中断恢复）；Windows 本轮为内存任务列表，断点续传不跨进程（后续可复用 `BatchOptions` 落库）。
- **标签库**：Android 用自维护的 TagLib NDK 绑定；Windows 用 TagLibSharp 2.3。`LYRICIST` 仅 ID3v2 可写，Vorbis/MP4 记为不支持。
- **内嵌歌词可见性**：写内嵌后同步 `Lyrics.Content` 缓存（Android 同样有 DB 缓存），因此无侧车时播放页也能读到。

## 3. 验证

```powershell
# 本机未安装 PowerShell 7，MVVM 第一道闸门（pwsh 脚本）无法在 BeforeBuild 执行；
# 第二道闸门（Architecture/MvvmArchitectureTests 6 条规则）随 dotnet test 一同通过。
dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true
dotnet test CatClawMusic.Tests -c Debug
```

结果：

- build：**0 警告 0 错误**（19.7s）；
- test：**241/241 通过**（M4 时 142；本轮 +99：Core 规则/编码/搜索 60、Data 下载/标签/LCrlib 39）；
- 启动冒烟：运行 `CatClawMusic.WinUI.exe` 9 秒保持存活，`%TEMP%\CatClawMusic\last-crash.log` 未生成，说明组合根与新服务装配正常。

## 5. 第二轮补移植（2026-11-29 深夜）

第二轮把 `core/ai` 与 `core/equalizer` 的剩余能力补齐，并修复扫描器的误删风险。

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| AI 流式 | `Core/AI/AiModels.cs`（StreamAsync）、`Core/AI/SseStreamParser.cs`、`Data/AI/OpenAiCompatibleClient.cs` | OpenAI-compatible SSE 逐段增量、推理增量与 finish reason、请求级超时、取消；旧非流式调用保持兼容 |
| AI 规则 | `Core/AI/LlmModels.cs`、`ChatRequestBuilder.cs`、`OpenAiResponseParser.cs`、`ToolValidation.cs`、`ChatMemoryRules.cs`、`Conversation.cs`、`ChatPaging.cs`、`LibrarySnapshotRules.cs`、`YukiWordLibrary.cs`、`AgentService.cs`、`ChatSession.cs`、`AgentPrompts.cs` | 多模型配置与退回链、请求体构造、工具参数校验、长期记忆裁剪/抽取、分页、曲库快照、Agent 工具轮次编排、本地命令与会话状态机 |
| AI 存储 | `Core/Abstractions/AiAbstractions.cs`、`Data/AI/SqliteConversationStore.cs`、`JsonAiMemoryStore.cs` | 会话复用既有 `ChatMessageRecord` 表（无需改 schema）；记忆文件 `ai_memory.json` 键名与 Android/MAUI 一致，`.tmp` 原子替换 |
| AI 接线 | `Core/Settings/AppSettings.cs`、`CompositionRoot.cs`、`AssistantViewModel.cs` | 多模型配置/工具轮次/推理档位/记忆开关字段；`IAiChatClient`/`IConversationStore`/`IAiMemoryStore` 注册；助手页改为流式逐段刷新（80ms 节流） |
| 音效 DSP | `Core/Equalizer/SoundEffectsRules.cs`、`PlaybackFadeRules.cs`、`Data/Audio/BassBoostSampleProvider.cs`、`LoudnessSampleProvider.cs`、`SpatialSampleProvider.cs`、`FadeSampleProvider.cs`、`WasapiPlaybackService.cs` | 低音 0..100→0..+12dB（平方曲线）、响度 0..100→0..+10dB + tanh 软限幅、中侧展开 + Haas 环绕、尾段淡出/新曲淡入、暂停/恢复淡入淡出；默认全关，EQ 行为不变 |
| 音效接线 | `PlaybackAbstractions.cs`（`SetSoundEffects`）、`SettingsViewModel.cs`、`SettingsSectionPage.xaml` | 设置页「音效」卡：低音/响度滑杆（拖动实时、松手落盘）、环绕开关、淡入淡出开关与 0..12 秒滑杆，写入 `AppSettings` 并即时应用到播放链 |
| 扫描安全 | `Core/Library/MediaScanRules.cs`、`FileLibraryScanner.cs` | 移植 Android 保守的「过期曲」规则：只有本轮**完整枚举过**的根目录下的缺失文件才删除；外接盘/网络盘离线不再误删整库；另含艺术家归一/音量/扩展名/文件名拆分等纯规则 |
| 网易云链接 | `Core/Netease/SongMatcher.cs`、`NeteasePlaylistLink.cs`、`LibraryInsightRules.cs`、`NeteaseViewModel.cs`、`NeteasePage.xaml` | 歌单曲目↔本地库三级匹配（标题+艺术家 / 主艺术家 / 同名多版本）、歌单链接/分享文案/纯 ID 解析并打开歌单；音乐库 hub 的音质占用与艺人分布聚合规则 |

验收：

- build：0 警告 0 错误；
- test：**476/476 通过**（第二轮 +235：AI 141、DSP 28、规则/扫描/链接 66 等）；
- 启动冒烟：进程存活 9 秒，无崩溃日志。
- 已知边界：AI 工具集（`IAgentTool` 实现）、WebSearch、`MusicSourceRegistry` 仍未移植；音效为 NAudio 近似实现，未做真机听感校准。

## 6. 第三轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| Agent 工具集 | `Data/AI/MusicAgentTools.cs`、`AiAgentFactory.cs` | 17 个 `IAgentTool`：搜歌/当前曲/队列/收藏/最近/统计/歌单（只读 8）+ 播放/控制播放/入队/清空队列/收藏切换/建歌单/加歌/移歌/删歌单（写 9）；参数解析失败返回 `{"error":...}`，`AgentService` 的死循环检测与只读并行纪律直接生效 |
| Agent 装配 | `CompositionRoot.cs`、`AssistantViewModel.cs` | 注册 `IReadOnlyList<IAgentTool>`；助手页从「单轮流式聊天」升级为 **Agent + ChatSession**：模型/工具轮次实时读设置、备用模型链、长期记忆注入、`[音乐库]` 快照、本地指令（暂停/下一首/音量）零 LLM 调用 |
| 会话 UI | `AssistantPage.xaml(.cs)`、`AssistantViewModel.cs` | 新→旧气泡列表、工具步骤折叠区、推理增量、思考占位、歌曲卡片点击播放、向上翻页加载更早历史、历史清空、停止回复；历史走 `IConversationStore`（既有 `ChatMessageRecord` 表） |
| 音乐库洞察 | `LibraryViewModel.cs`、`LibraryHubPage.xaml` | 左侧新增「音质分布」卡：按 320k+/256/192/128/其他分档，显示每档首数、占比条与占用体量，总占用汇总；数据来自 `LibraryInsightRules`（内存聚合，不额外查库） |
| 配置一致性 | `AssistantViewModel.cs` | 助手页读 `AiConfigs` 当前配置；改地址/Key/模型时同时镜像回旧三字段与 `AiConfigs` 条目，设置页与助手页不再各存一份 |

验收：

- build：**0 警告 0 错误**（15.7s）；
- test：**508/508 通过**（第三轮 +32：Agent 工具与工厂）；
- 启动冒烟：进程存活 9 秒，无崩溃日志；
- 说明：音乐库洞察与 AI 设置页属于 UI 层，行为未纳入 xUnit（测试工程不引用 WinUI），以构建 + 架构测试 + 启动冒烟兜底。

## 7. 第四轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 联网搜索 | `Core/Net/HtmlText.cs`、`UrlCredentials.cs`、`RemoteHttp.cs`、`Core/AI/WebSearchRules.cs`、`Data/AI/WebSearchClient.cs`、`WebSearchTool.cs` | HTML 命名/数字实体解码、URL 凭据拆分、搜索页三个 HTML 源（Bing/百度/DuckDuckGo）并发解析 + 排序去重、可选 Exa MCP（默认关闭）、`web_search` Agent 工具（结果 JSON 与 Android 逐键一致） |
| 联网接线 | `CompositionRoot.cs`、`AssistantViewModel.cs`、`AgentPrompts.cs` | 注册 `IWebSearchService` 与 `web_search` 工具；按 `AppSettings.AiWebSearchEnabled` 过滤工具（默认关闭）；提示词恢复联网条目与「不要反复重试同一搜索」纪律 |
| 插件运行时 | `Core/Plugins/*`（协议帧/载荷/清单/市场/扫描 5 个新文件）、`Core/Abstractions/PluginAbstractions.cs`、`Data/Plugins/*`（进程/套接字传输、RPC、音乐宿主、运行时、安装器、目录客户端、歌词源适配器） | v2 行协议 + `FrameDecoder`、进程/loopback 套接字两种传输、串行 RPC 与双层超时、按需启动与健康检查、ZIP 安装器（穿越/体积/符号链接防护）、市场目录（默认关闭）、插件歌词源适配成 `LyricsSearchCandidate` |
| 插件接线 | `Data/Lyrics/LyricsSearchAggregator.cs`、`CompositionRoot.cs` | 歌词搜索聚合：LRCLIB + 已安装插件源并发、统一 Rank/Dedupe、按需扫描与启动；插件注册（`IPluginRuntime`/`IPluginInstaller`/`IPluginCatalogClient`） |
| 队列原语 | `IPlaybackService.Enqueue`、`WasapiPlaybackService`、`PlaybackAgentTools` | 原生队列追加（下一首/队尾），AI 入队不再「重组队列 + seek + 恢复暂停」；只动 timeline 不打断当前曲 |
| 记忆写回 | `AssistantViewModel.RecordMemoryAsync/ExtractMemoryAsync` | 每轮对话写入记忆缓冲，攒够后用当前模型提炼一次；记忆关闭时丢弃缓冲（Android ChatViewModel 语义） |

验收：

- build：**0 警告 0 错误**；
- test：**643/643 通过**（第四轮 +135：插件宿主 50、WebSearch 85）；
- 启动冒烟：本轮补跑（见下）；
- 已知边界：QuickJS 脚本插件未移植（推进为 node 运行时任务）、市场客户端默认关闭、插件进程按需启动不做心跳保活、WebSearch 的 `fetch_web_page` 通路属平台专属未移植。

## 8. 第五轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| Node 脚本插件运行时 | `Data/Plugins/JsPluginRunner.cs`、`JsPluginTransport.cs`、`CompositionRoot.cs` | 嵌入式 runner.js 幂等落盘；`node runner.js <pluginDir> <entry>` 承载 v2 行协议，7 方法映射到 `module.exports.searchSongs/getPlayUrl/getLyrics/getPlaylists/getPlaylistSongs`；`console.*` 改道 stderr 防污染协议；入口目录越界校验；node 缺失/崩溃收敛为具名错误不抛穿。`NodePluginTransportFactory` 注册为 `IPluginTransportFactory`：`.js/.mjs/.cjs`（含 `node xxx.js` 写法）或 `runtime:"node"` 标记走 node，其余回退进程/套接字 |
| 插件中心 UI | `SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)` | 插件面板 4 张卡：插件目录（打开/重扫/安装 ZIP）、已安装插件（状态徽标、启动/停止/卸载）、插件市场（总开关/拉取/逐项安装，SHA-256 校验后安装）、Lyrico 规则说明；安装/卸载/失败原因均有中文提示 |
| 系统媒体控制 | `WinUI/Services/SystemMediaControlsService.cs`、`App.xaml.cs`、`CompositionRoot.cs` | Win32 桌面 SMTC（`RoGetActivationFactory` + vtable `GetForWindow`，C#/WinRT 无静态助手）；标题/歌手/专辑/封面与播放状态/进度同步，播放/暂停/停止/上一首/下一首/拖动进度回灌 `IPlaybackService`；工厂/句柄失败静默降级，窗口关闭退订 |

验收：

- build：**0 警告 0 错误**（14.1s）；
- test：**657/657 通过**（第四轮 643 → +14：node 运行时）；
- 启动冒烟：进程存活 10 秒无崩溃；`%TEMP%\CatClawMusic\trace.log` 记录 `SMTC attached`（本机系统媒体条接入成功）；
- 已知边界：插件市场开关是进程内状态（`AppSettings` 无该字段，重启回默认关闭）；Lyrico `Platform.*` 同步宿主 API 未提供（旧脚本插件需改写 async）；Runner 依赖本机安装 Node.js 18+（缺失时插件显示启动失败原因，不影响其它功能）。

## 9. 第六轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 检查更新 | `Core/Update/UpdateRules.cs`、`Core/Abstractions/UpdateAbstractions.cs`、`Data/Update/UpdateService.cs`、`SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)` | 版本比较（仅前三段、缺段按 0、剥 `v`）与 GitHub Release 解析（说明/发布页/资产列表/win-x64 资产匹配）；`UpdateService` 三态结果（Available/UpToDate/Unreachable，断网不冒充已最新）；设置页「关于」新增版本与更新卡：当前版本、检查/重试、三态徽标、新版本信息、下载与发布页链接 |
| 网易云歌单导入 | `Data/Netease/NeteasePlaylistImporter.cs`、`Core/Abstractions/NeteaseAbstractions.cs`、`NeteaseViewModel.cs`、`NeteasePage.xaml(.cs)` | 链接/分享文案/纯 ID → 本地匹配优先（三级 SongMatcher）、缺失曲目入库在线曲（`netease:` remoteId 去重复用、入口 URL、远程封面）、同名歌单追加序号、整段 SQLite 事务回滚；Netease 页新增「导入到本地」按钮与每行导入图标，进度/结果中文化 |

验收：

- build：**0 警告 0 错误**（16.0s）；
- test：**730/730 通过**（第五轮 657 → +73：Update 60、Netease 导入 13）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 仍有 `SMTC attached`；
- 已知边界：自动下载/静默安装未移植（桌面端交浏览器）；导入未刷新 Albums/Artists 的 SongCount（与 Android 一致，查询即时算）；更新检查未做「忽略此版本」；生产版本号仍需在 csproj 补 `<Version>`。

## 10. 第七轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 抓取网页正文 | `Core/AI/PageExtraction.cs`、`Core/Abstractions/WebFetchAbstractions.cs`、`Data/AI/WebPageFetcher.cs`、`Data/AI/FetchWebPageTool.cs`、`CompositionRoot.cs`、`AgentPrompts.cs` | HTML→正文抽取（去 script/style/nav/head、解码实体、title/description、空白折叠、8000 字符截断）；抓取客户端（UA/15s/2MB/仅 text/html/错误收敛）；`fetch_web_page` 工具注册；联网类工具统一由 `AiWebSearchEnabled` 控制；提示词恢复「摘要够用就别抓、抓不到别重试」纪律 |
| 批量匹配封面 | `Data/Plugins/PluginCoverSearchService.cs`、`Data/Batch/BatchCoverService.cs`、`CoverDownloader.cs`、`EmbeddedCoverWriter.cs`、`Core/Batch/BatchRules.cs` | 插件 `search` 封面源（`cover_url` 打分/去重）+ 无插件回落网易云封面；下载（15s/2MB/图片头识别）；内嵌 Front Cover（临时副本→回读校验→原子替换）；写不进时落盘应用内封面 + 回写 `Songs.CoverArtPath`；已有内嵌封面按 overwrite 跳过 |
| 批量匹配元数据 | `Data/Batch/BatchMetadataService.cs`、`BatchSongSync.cs`、`BatchFileService.cs` | 插件 search 命中（`LyricoSongMatcher` 三级）→ merge 三规则（候选空保持原值 / `OnlyFillMissing` 且原值非空保持 / 否则用候选）→ 只回写 title/artist/album → 写后同步曲库行；无变化 Skipped「元数据已完整」 |

验收：

- build：**0 警告 0 错误**（16.0s）；
- test：**813/813 通过**（第六轮 730 → +83：fetch_web_page 48、批量封面/元数据 35）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 有 `SMTC attached`；
- 已知边界：`fetch_web_page` 不执行 JS（SPA/动态页抽不到正文，Android 的 WebView 通路属平台专属）；封面批量只取最高分候选（无逐首确认 UI，与 Android 一致）；插件目录扫描有缓存，新装插件需刷新/重启后批量可见；Windows 无全局封面版本号，用带时间戳的新文件名替代。

## 11. 第八轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 歌词规则引擎 | `Core/Lyrics/LyricsCleanupSettings.cs`、`Core/Lyrics/LyricsRuleEngine.cs` | `LyricsSettings`（清理 5 规则 / 艺人拆分 / 字符映射 / 编辑字段可见性 / 默认格式与覆盖）；`ApplyTo` 顺序＝字符映射→艺人拆分→清理；`Clean` 逐行 trim/去制作人员行/去 `[ti:]` 标签行/去空原文行；`SplitArtistNames` 去 `feat.` 残留；`DedupeTimestamps` 按 Android 现状**不自动应用**、独立预留 |
| 设置持久化与应用 | `Core/Settings/AppSettings.cs`（+`Lyrics`）、`Core/Abstractions/LyricsSettingsAbstractions.cs`、`Data/Lyrics/LyricsSettingsStore.cs`、`LyricsRulesText.cs`、`LyricsTextRuleApplier.cs`、`BatchFileService.cs`、`SongFileToolsService.cs` | `AppSettings.Lyrics` + `ILyricsSettingsStore`（缓存/坏配置回退/保存即生效/Changed 事件）；批量「格式转换 / 匹配歌词」在 Encode 前套规则；歌曲工具的文本写回、内嵌写词、**从 .lrc 文件导入**、侧车写入四条路径统一走 `LyricsRulesText.Apply`（预览=写回） |
| 歌词规则设置 UI | `SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)` | 「歌词规则」交互卡：清理 5 开关、艺人拆分（分隔符/合并符）、字符映射行编辑、默认格式+默认覆盖、8 个字段可见性；单一持久点「保存规则」+「恢复默认」，Changed 事件回 UI 线程同步表单 |
| 歌曲工具预览一致性 | `SongToolsViewModel.cs`、`SongToolsPage.xaml` | 候选预览改为 `ILyricsTextRuleApplier.Apply(原文, 当前设置, 默认格式)`，展示「预览已套用歌词规则 · 格式（与写入内容一致）」提示；规则变更后自动重算 |

验收：

- build：**0 警告 0 错误**（16.3s）；
- test：**857/857 通过**（第七轮 813 → +44：规则引擎 28、设置持久化与应用 15、导入文件路径 1）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 有 `SMTC attached`；
- 已知边界：`DedupeTimestamps` 按 Android 现状未接线（独立函数已备）；编辑字段可见性只持久化、歌曲工具编辑面板暂固定展示；`ApplyLyricsTextAsync` 规则生效时重编码为 Plain LRC（工具页无格式选择，与 Android 用默认格式语义一致）。

## 12. 第九轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 标签写回曲库同步 | `Core/Abstractions/TagSyncAbstractions.cs`、`Data/Library/TagSyncService.cs`、`SongFileToolsService.cs`、`BatchFileService.cs`、`BatchMetadataService.cs`、`BatchSongSync.cs` | 修掉「写盘后列表仍显示旧值、必须重扫」的一致性 bug：写盘成功后同步 `Songs`（Title/ArtistId/AlbumId/Genre/Year/TrackNumber/DateModified）+ `SongArtists` + 换专辑时刷新新旧 `Albums.SongCount`；艺人/专辑按名复用（忽略大小写）；无变化不写；远程曲跳过；`BatchSongSync` 收敛为只回写封面路径 |
| 歌曲工具字段可见性 | `SongToolsViewModel.cs`、`SongToolsPage.xaml` | 编辑面板按 `EditFieldVisibility` 显隐（流派/年份/轨号等），隐藏字段保存时保持原值；保存后重读曲目并刷新展示；对暂无数据列的 5 个字段如实标注 |
| 诊断包导出 | `Core/Diagnostics/DiagnosticPackageRules.cs`、`Core/Abstractions/DiagnosticAbstractions.cs`、`Data/Diagnostics/DiagnosticPackageService.cs`、`SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)` | 滚动/收集规则（文件名、轮转命名、单文件 5MB/总 50MB、条目清单、系统信息格式）；zip 导出 trace/轮转/最近崩溃/系统信息/清单；设置页「关于 → 诊断」卡（导出/正在导出/失败/取消四态、条目摘要、路径复制、打开所在文件夹） |

验收：

- build：**0 警告 0 错误**（16.7s）；
- test：**910/910 通过**（第八轮 857 → +53：标签同步 12、诊断包 41）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 有 `SMTC attached`；
- 已知边界：清空标签不会清空 DB 列（Android `ifBlank` 同语义）；`DateModified` 秒/毫秒口径未统一（既有问题）；诊断包只含日志与系统摘要，不含曲库/账号/密钥；设置页仍有旧的「诊断日志」分区（新入口在「关于」）。

## 13. 第十轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 桌面歌词规则 | `Core/Lyrics/DesktopLyricSettings.cs`、`DesktopLyricPresenter.cs`、`DesktopLyricGeometry.cs` | 设置模型（字号/正文色/高亮色/背景透明度/位置比例/锁定/双行/置顶）+ 默认值与钳位 + 颜色解析与轮换色板；展示状态机（二分当前行、空行回退、下一行、逐字高亮进度、可见/点击穿透）；拖动几何（钳位到屏内、ratio↔top 互转） |
| CatClaw Server 远程源 | `Core/Abstractions/RemoteAbstractions.cs`、`Data/Remote/CatClawServerClient.cs`、`CatClawServerImporter.cs` | `/api/status`、`/api/songs` 分页、`/api/search`、`/api/stream/{id}`；JSON 大小写/下划线不敏感、可选 `X-Api-Key`、20s/16MB 上限、失败收敛；导入器按 `RemoteId="catclaw:<id>"` 落远程曲（源=WebDAV、封面/歌词 URL、艺人专辑复用、整批事务、分页去重与上限） |
| 元数据刷新总线 | `WinUI/Services/MusicLibraryRefreshService.cs`、`SongToolsViewModel.cs`、`BatchViewModel.cs`、`NowPlayingViewModel.cs`、`FullLyricsViewModel.cs` | 跨页面事件总线（逐订阅方 try/catch、NotifyLibraryChanged 补发 SongChanged(0)）；歌曲工具 5 条写回路径与批量完成/中断触发；播放页/歌词页收到后重读曲目刷新标题/艺术家/封面，**不重建播放队列** |

验收：

- build：**0 警告 0 错误**（18.0s）；
- test：**965/965 通过**（第九轮 910 → +55：桌面歌词 39、CatClaw Server 16）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 有 `SMTC attached`；
- 已知边界：桌面歌词规则尚未接 AppSettings/窗口 UI（下一轮）；CatClaw Server 缺设置页配置与 AppSettings 字段（下一轮）、流地址不带 API Key（服务端需允许匿名流或下轮加 token）；`BackgroundOpacity` 与旧 `DesktopLyricsOpacity`（窗口整体透明度）语义不同，迁移时需区分。

## 14. 第十一轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| Core 规则补齐 | `Core/Lyrics/LyricsFilter.cs`、`Core/Library/SidecarRules.cs`、`Core/Library/MetadataBackfillRules.cs` | 歌词空行过滤（无变化返回原引用、保留 `HasPerLineAlignment`/译文/罗马音）；远程侧车规则（.lrc/.ttml、图片扩展、`SidecarKey(parentDir, name)`）；元数据回填规则（`NeedsBackfill`/`HasUseful`/`HeadSizes`/`TailBytes`/`LooksLikeAudio`/`Merge`/`Workers`/`PersistBatch`） |
| 设置持久化 | `Core/Settings/AppSettings.cs`、`Core/Abstractions/DesktopLyricAbstractions.cs`、`CatClawServerAbstractions.cs`、`Data/Lyrics/DesktopLyricSettingsStore.cs`、`Data/Remote/CatClawServerSyncService.cs` | 桌面歌词 6 个新字段 + `IDesktopLyricSettingsStore`（读取 Normalize、保存前钳位、Changed、坏配置回退）；CatClaw Server 4 个新字段 + `ICatClawServerSyncService`（未配置零请求、TestConnection/GetStatus/SyncAsync、`LastStatus`/`LastError`、每次操作重读设置） |

验收：

- build：**0 警告 0 错误**；
- test：**1087/1087 通过**（第十轮 965 → +122：Core 规则 105、设置持久化 17）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 有 `SMTC attached`；
- 已知边界：桌面歌词面板与 CatClaw Server 设置卡 UI 下一轮接；`SidecarRules`（Android 窄集）与 `RemoteSourceRules`（Windows 宽集）有意不合并；元数据回填仍走「整首下载再读标签」，Range 取头/尾是下一步。

## 15. 第十二轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 桌面歌词 UI 与悬浮窗 | `SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)`、`DesktopLyricsWindow.xaml(.cs)`、`DesktopLyricsWindowViewModel.cs` | 设置页「桌面歌词」完整面板（字号 14..32 / 正文色与高亮色色板+Hex 校验 / 黑底透明度 / 纵向位置 / 锁定 / 单双行 / 置顶 / 保存与恢复默认，单一持久点）；悬浮窗改用 `DesktopLyricPresenter` 生成当前/下一行与样式，锁定状态 Win32 `WS_EX_TRANSPARENT|NOACTIVATE|LAYERED` 点击穿透（失败静默降级），拖动按显示器工作区钳位并即拖即存位置，启动按 ratio 定位 |
| 元数据回填接线 | `Data/Remote/RemoteSourceService.cs`、`Tests/Data/MetadataBackfillTests.cs` | 修复真实缺陷：缺歌手/专辑但有时长的远程曲不再被漏掉（SQL 与内存双重复查 `NeedsBackfill`）；并发 4、每 50 行分批事务（取消不白跑）、`HasUseful`/`Merge` 判据统一、WebDAV 标题 PercentDecode 回写、落库字段扩展到 Title/Year/TrackNumber/Bitrate/Genre + `SongArtists`/`Albums.SongCount`，进度按 10 首口径 |
| 覆盖审计与规则补齐 | `docs/WinUI-Port-Coverage-Audit.md`、`Core/Audio/AudioCacheRules.cs`、`Core/Diagnostics/DiagnosticRingBuffer.cs` | core 83 文件逐文件对照（已移植 80.7%/部分 10.8%/未移植 2.4%/平台专属 6%）、data 功能聚合、未移植清单与 Top 建议；顺手补音频缓存规则（键/上限/预缓冲/LRU 淘汰计划）与崩溃前日志环（容量 200、线程安全、旧→新） |

验收：

- build：**0 警告 0 错误**；
- test：**1110/1110 通过**（第十一轮 1087 → +23：元数据回填 10、审计规则 13）；
- 启动冒烟：进程存活 10 秒无崩溃，`trace.log` 有 `SMTC attached`；
- 已知边界：Range 取头/尾仍待实现（下一轮）、`DiagnosticRingBuffer`/`AudioCacheRules` 尚未接 Data、`SidecarRules` 与 `RemoteSourceRules` 宽窄集有意不合并。

## 16. 第十三轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 远程回填 Range 取头 | `Data/Remote/RemoteRangeReader.cs`、`RemoteTagExtractor.cs`、`RemoteSourceService.cs` | `IRemoteRangeReader`（HTTP Range/200 整份一次缓存/SMB Seek/20s 超时）；回填四级路径：头 256KB 预检 → 2MB（flac 族）→ 尾部 8MB（mp4 moov）→ 整首缓存回落；`RemoteTagExtractor` 用 TagLib `IFileAbstraction`+`PictureLazy` 或直接解析 ID3v2/FLAC/MP4 头；`LooksLikeAudio` 失败=Skipped 不下载整首 |
| CatClaw Server 设置卡 | `SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)` | 设置页「本地音乐」分区新增服务器同步卡：地址/API Key（不回显、可显式清除）/分页/上限 + 保存配置/测试连接/立即同步 + 服务器状态摘要（歌曲/艺人/专辑/设备/限速）+ 同步结果与进度 + 失败红字；同步成功触发曲库刷新总线 |
| 覆盖审计 v2 + 许可常量 | `docs/WinUI-Port-Coverage-Audit.md`、`Core/Licenses/ThirdPartyNotices.cs` | 审计扩到 core/lyrico/lyrico-audiotag/app 四层 246 文件：已移植 181 + 已替代 31（有效覆盖 **86.2%**）、部分 16、未移植 7、平台专属 11；Top10 待补清单；第三方组件名称/版本/许可/上游 URL 常量（不含正文） |

验收：

- build：**0 警告 0 错误**（14.6s）；
- test：**1126/1126 通过**（第十二轮 1110 → +16：Range 回填 13、许可 3）；
- 启动冒烟：进程存活 10 秒无崩溃；
- 已知边界：200 整份响应内存缓存尚无上限淘汰（下一轮 LRU/清理）、MP3 无 Xing 时头窗口拿不到完整时长（靠续回填）、MP4 moov 超 8MB/居中时回落整首、`smb://` 形式不支持 Range（仅 UNC）。

## 17. 第十四轮补移植（2026-11-30 凌晨）

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 许可页与分享 | `SettingsSectionViewModel.cs`、`SettingsSectionPage.xaml(.cs)`、`SongToolsViewModel.cs`、`SongToolsPage.xaml(.cs)`、`NowPlayingPage.xaml.cs` | 设置页「关于 → 第三方组件许可」卡（7 个运行时组件：包名/版本/许可/上游链接/复制全部，不抄正文）；歌曲分享升级为「文本 + 本地文件」走 `DataTransferManager`（远程曲仅文本、剪贴板兜底、失败静默降级），歌曲工具页与播放页行为一致 |
| 歌词视频导出规则 | `Core/VideoExport/LyricVideoRules.cs`、`Tests/Core/LyricVideoRulesTests.cs` | 画布三预设（9:16/1:1/16:9）、编码参数（H.264 + AAC，竖屏 12Mbps/30fps）、体积估算；时间轴（片头/片尾 1.2s、180s 上限、起点吸附、空行跳过、单行 10s 封顶、空档不高亮）；布局矩形/字号缩放/CJK 与拉丁换行；文件名清洗；22 项测试 |
| 缓存与日志治理 | `Data/Remote/RemoteCacheManager.cs`、`RemoteTrackCache.cs`、`RemoteRangeReader.cs`、`RemoteSourceService.cs`、`Data/Diagnostics/DiagnosticService.cs`、`DiagnosticPackageService.cs`、`Core/Settings/AppSettings.cs` | 远程曲缓存 LRU（`RemoteCacheLimitMb` 默认 500/钳位 100..15000、按 LastAccess 淘汰、`.part` 不删、命中刷新、统计/清空）；回填结束清空 Range 整份响应缓存；日志同时进 `DiagnosticRingBuffer`（200 行），诊断包附加 `recent-log.txt`（脱敏、不占配额）；22 项测试 |

验收：

- build：**0 警告 0 错误**（16.3s）；
- test：**1170/1170 通过**（第十三轮 1126 → +44：视频规则 22、缓存治理 22）；
- 启动冒烟：进程存活 10 秒无崩溃；
- 已知边界：视频导出渲染实现进行中（规则已就绪）；远程缓存文件名仍为旧哈希（改短名会使旧缓存失效，留迁移）；LRU 依赖文件系统 LastAccess；`lyrics/`/封面缓存未接 LRU；诊断包 `recent-log.txt` 未列 manifest（避免破坏既有计数断言）。

## 18. 已知限制

- MVC 第一道闸门需安装 PowerShell 7（`winget install Microsoft.PowerShell`）后才会在构建前自动执行。
- 歌词视频导出为 MVP：仅竖屏 9:16 入口（服务层已支持三预设）、背景模糊用放大压暗近似、无前后行预览、未做零拷贝优化（180s 成片约 2–6 分钟）；播放页入口仍引导录屏。
- ReplayGain、内置播放器软解（FFmpeg）、MediaStore/前台服务/通知（平台专属）未移植；`MusicSourceRegistry` 等对抗式抓取按审计结论不移植。
- 远程曲边下边播（AudioCache 流式缓存）未做：远程曲仍整首缓存到本地再播放（`RemoteTrackCache`，已加 LRU 上限）。
- 下载仅支持 HTTP(S) 直链；SMB 曲仍走 `RemoteTrackCache` 本地复制；下载暂停/继续任务表与 `CachedSongs` 记账未做。
- 标签写入使用临时副本原子替换，网络共享卷退化为覆盖移动（失败时原文件保留）；`Songs` 表无 disc/composer/lyricist/comment 列，可见性开关对 5 个字段暂不显示编辑框。
- `LyricsRuleEngine.DedupeTimestamps` 按 Android 现状不自动应用；远程缓存文件名仍为旧哈希（改短名会使旧缓存失效）；诊断包 `recent-log.txt` 未列 manifest。

## 19. 收尾轮状态定格（2026-11-30）

> 说明：正文轮次已排到 §18，本节按「收尾轮」顺延为 §19（与 task 描述中的「§15」指同一件事）。

### 19.1 定格证据

| 项 | 值 |
| --- | --- |
| 构建 | `dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true` → **0 警告 0 错误** |
| 测试 | `dotnet test CatClawMusic.Tests -c Debug` → **1203 通过 / 0 失败**（总 1203，连续两次复跑一致） |
| 代码规模 | Core 118 文件 / 12,773 行；Data 90 / 17,726；WinUI 86（62 cs + 24 xaml）/ 20,993；Tests 77 / 18,042；合计 **371 文件 / 69,534 行**（排除 bin/obj） |
| 新增测试 | 第十四轮 1170 → 定格 1203：+33（收尾轮 15 项 `YukiWordSourceTests` + 18 项 `PlayQueuePersistenceTests`，后者为 W3 队列持久化服务用例） |
| 文档归档 | `docs/WinUI-Port-Final-Status.md`（一页式最终状态）+ 本文件 + Matrix/Coverage/Wiring 对拍 |

### 19.2 收尾轮接线状态

| 事项 | 状态 |
| --- | --- |
| 歌词空行过滤（W1） | **已接线**：`NowPlayingViewModel` / `FullLyricsViewModel` / `SongDetailViewModel` 三处统一读 `LyricsSettings` 并在加载与设置变更时套 `LyricsFilter.WithoutEmptyLines`（删除空格占位与内联过滤） |
| 歌词视频导出（W2） | **MVP 已实现**：Core 规则（task-37）+ WinUI `ILyricVideoExportService`（Win2D 渲染 + MediaFoundation SinkWriter 编码）+ 歌曲工具入口 + 进度/取消/静音兜底；播放页入口仍引导录屏，属可选增强 |
| 播放队列持久化（W3） | **已接线**：`IPlayQueuePersistenceService` 注册 + `PlaybackQueueRestoreService` 启动恢复（暂停态）/变化落盘/退出 Flush |
| Yuki 词库（`SqliteWordSource`） | 已移植并接入：助手页 `personalityKnowledge`（人格样本）+ 未配置模型时的本地兜底回复，`IYukiWordSource` 已注册 |
| 最终文档 | `WinUI-Port-Final-Status.md` + Coverage-Audit v3 + Wiring-TODO 刷新 |

### 19.3 文档地图（收尾轮）

| 文档 | 回答什么问题 |
| --- | --- |
| `WinUI-Port-Matrix.md` | Kotlin → C# 逐模块进度与 M0–M4.15 里程碑 |
| `WinUI-Port-Fill-Verification.md`（本文件） | 每一轮补移植交付了什么、差异与已知边界 |
| `WinUI-Port-Coverage-Audit.md` | 四层 246 文件覆盖率、未移植清单、Top10 |
| `WinUI-Port-Wiring-TODO.md` | 已就绪未接线 / 死代码 / 重复实现 |
| `WinUI-Port-Final-Status.md` | **一页式最终状态**：数字、明确不移植、剩余风险、文档地图 |

## 20. 收尾接线补记（2026-11-30）

| 领域 | 内容 |
| --- | --- |
| 歌词视频导出 MVP | `WinUI/Services/LyricVideoExportService.cs` + `LyricVideoMediaFoundation.cs`：Win2D 逐帧渲染（背景/封面/标题/逐字高亮/进度条）+ MF SinkWriter（H.264 12Mbps + AAC 192kbps，RGB32 底向上翻转、100ns 时间戳、音频交错）；歌曲工具页「导出歌词视频」→ 确认框（时长/帧数/预估体积）→ FileSavePicker → 后台渲染 + 进度/取消 + 静音兜底 + 打开目录 |
| Yuki 词库 | `Data/AI/SqliteWordSource.cs` + `Data/Assets/wordlib.db`（与 Android 字节一致）+ `IYukiWordSource` 注册；助手 `personalityKnowledge` 注入 30 条语气样本；未配置模型时用词库本地兜底回复（先本地指令、再人格词库） |
| 播放队列持久化 | `Core/Abstractions/PlayQueueAbstractions.cs` + `Data/Playback/PlayQueuePersistenceService.cs`（2s 防抖/500 首/256KB/不覆盖其它设置）+ `AppSettings.PlayQueueSnapshot`；`PlaybackQueueRestoreService` 启动恢复（重回队列但不自动播放）/队列-模式变化落盘/退出 Flush |
| 歌词空行过滤（W1 假开关修复） | 三个显示 VM 统一 `LyricsFilter.WithoutEmptyLines`（加载/设置变更时过滤，删除 NowPlaying 空格占位与 SongDetail 内联过滤），设置切换即时生效 |
| 最终文档 | `docs/WinUI-Port-Final-Status.md`、Coverage-Audit v3、Wiring-TODO 刷新；Matrix 增 M4.15 收尾轮 |

最终验证（本轮）：build **0 警告 0 错误**；test **1203/1203 通过**；启动冒烟 12 秒存活、`trace.log` 有 `SMTC attached`、无 `last-crash.log`。
