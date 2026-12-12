# CatClaw Music · Windows UI 重设计进度

> 设计源：`design/windows-ui-redesign/`（HTML 可点击 Demo）
> 目标：按 Windows 桌面语言重做全部页面，替换"安卓页面硬搬"。

## 目标与节奏

| 阶段 | 范围 | 状态 |
| --- | --- | --- |
| **P0-1 设计系统** | 颜色/字体/按钮/导航/卡片/搜索框令牌（`Styles/FluentDesign.xaml`） | ✅ 已完成 |
| **P0-2 Shell** | 标题栏（品牌 + 全局搜索占位 + 主题切换 + 窗口按钮）、左侧分组侧边栏、内容卡、全局播放条 | ✅ 已完成 |
| **P0-3 发现页** | Hero 每日推荐 + 4 个快捷入口 + 为你推荐/专辑/艺人网格（`ItemsRepeater + UniformGridLayout`） | ✅ 已完成 |
| **P0-4 音乐库** | 左侧筛选栏 + 搜索/排序 + 歌曲/收藏/最近/专辑/艺人列表（表格化行） | ✅ 已完成 |
| **P0-5 设置** | 双栏分组卡片（外观 / 音源 / 扩展 / 系统），统一新令牌 | ✅ 已完成 |
| **P0-6 正在播放** | 左栏封面/标题/进度/控制 + 右栏工具/歌词卡/接下来播放 | ✅ 已完成 |
| P1 | 队列 ✅ / 下载 ✅ / 歌单 ✅ / 远程 ✅ / 统计 ✅ / 在线 ✅ / 批量 ✅ / 工具 ✅ / 歌曲详情 ✅ / 关于 ✅ / 插件 / 搜索 | 🚧 进行中 |
| P2 | 全屏歌词 ✅ / 桌面歌词（待精修）/ 动效与深色细节 | 🚧 进行中 |

## 本轮（P0-1 + P0-2）交付

### 设计令牌 `CatClawMusic.WinUI/Styles/FluentDesign.xaml`

- 颜色：`AppAccentBrush #5B6CFF`、文本三级、表面/侧栏/播放条/边框/分隔/悬停、成功/警告/危险。
- 字体：`AppPageTitleStyle`（25）、`AppSectionTitleStyle`（16）、`AppPageSubtitleStyle`（12.5）、`AppCaptionStyle`（11）、`AppNavLabelStyle`。
- 组件：`AppPrimaryButtonStyle` / `AppSecondaryButtonStyle` / `AppGhostButtonStyle` / `AppIconButtonStyle` / `AppCaptionButtonStyle` / `AppNavButtonStyle`（自定义模板 + 状态）、`AppSidebarBorderStyle` / `AppContentCardStyle` / `AppPlayerBarStyle` / `AppSearchBoxStyle`。
- 已合并进 `App.xaml` 的 `MergedDictionaries`；旧页面继续使用旧画刷（`TextPrimaryBrush` 等），迁移完成后删除。

### 新 Shell `ShellWindow.xaml` + `.cs`

- **标题栏**：品牌标识 + 应用名 + 居中全局搜索框（占位，后续接 SearchPage）+ 明暗主题切换 + 最小化/最大化/关闭。
- **侧边栏**（252px，分组）：播放（正在播放/播放队列/全屏歌词）、发现（发现/歌单）、音乐库（音乐库/聆听统计）、在线与远程（在线音乐/下载管理/远程源）、工具（歌曲工具/批量处理/AI 助手）；底部固定「设置」+ 本地账户。
- **内容区**：圆角玻璃卡片承载 `Frame`；导航项单选高亮（代码直接驱动背景，避免 ToggleButton 状态回滚问题）。
- **全局播放条**：封面 + 标题/艺人 + 上一首/播放/下一首 + 进度与时间 + 歌词/队列/循环/音量。
- **主题**：浅色默认，标题栏按钮可手动切换深色；全屏歌词页自动深色。
- **导航联动**：`ContentFrame.Navigated` 自动同步侧边栏选中项；`ShellViewModel` 补齐 `OpenFullLyrics/OpenDownloads/OpenBatch/OpenSongTools/OpenAssistant` 命令；启动落地页改为「播放中→正在播放，否则→发现」。
- **窗口**：默认 21:9（1680×720，按工作区自适应），薄亚克力窗口底板保留。

### 验证

- `dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true` → **0 警告 0 错误**
- `dotnet test CatClawMusic.Tests -c Debug` → **1261/1261 通过**
- 启动冒烟：`Backdrop: ThinAcrylic`、`SMTC attached`、`ShellWindow loaded`，无崩溃
- 截图：`artifacts/shell-new-5.png`（发现·浅色）、`artifacts/shell-settings-3.png`（设置·浅色）、`artifacts/shell-dark-3.png`（设置·深色）

## 第 2 轮（发现页迁移）

- 重写 `DiscoverPage.xaml` 浏览区：Hero 每日推荐卡（封面 + 标题/艺人 + 播放全部/换一批）、4 个快捷入口（问问 Yuki / 随便听听 / 最多播放 / 我的收藏）、三个推荐区（为你推荐 / 专辑推荐 / 常听艺人）。
- 新增页面模板 `DiscoverHeroTemplate` / `DiscoverSongCard` / `DiscoverAlbumCard` / `DiscoverArtistCard`，全部使用新设计令牌（`AppPageTitleStyle`、`AppPrimaryButtonStyle`、`AppTextPrimaryBrush` 等）。
- 使用 `ItemsRepeater + UniformGridLayout` 实现自适应网格；保留原有搜索浮层与全部数据绑定/命令（播放、换一批、打开全部、搜索）。
- 侧边栏行高 31→29、分组间距收紧，720px 高度下「工具」组（含 AI 助手）与「设置」全部可见。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/discover-redesign.png`、`artifacts/discover-redesign-scrolled.png`。

## 第 3 轮（音乐库迁移）

- 重写 `LibraryPage.xaml`：页面标题/统计（歌曲/收藏/专辑/艺人）+ 右侧刷新；左侧「浏览」筛选栏（全部歌曲/我的收藏/最近播放/专辑/艺人）；右侧搜索框 + 排序下拉 + 计数 + 列表卡片。
- 歌曲/专辑/艺人行模板全部改为新令牌（`AppTextPrimaryBrush` 等），行容器圆角 8、悬停高亮；保留原有收藏、加入歌单、点击播放/打开专辑/艺人等全部行为。
- 左侧筛选选中态由代码驱动（自定义 ToggleButton 模板不自动回滚 IsChecked），并随 tab 切换即时更新。
- 「音乐库」导航改为直接进入列表页（`AppRoute.LibraryList` + `LibraryTab.Songs`），不再先经过旧 Hub 页。
- 修复一个隐藏的 XAML 编译问题：`ViewModel.State.CountText` 不存在（CountText 属于 `QualitySliceRow`），改用 `VisibleSongCount`。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/library-redesign.png`。

## 第 4 轮（播放队列迁移）

- 重写 `QueuePage.xaml`：标题/统计 + 右侧「循环模式 / 清空队列」；「当前播放 / 历史播放」胶囊切换；列表卡片 + 新行模板（当前播放高亮、封面、标题/艺人、专辑、时长、移除、上移/下移）。
- 行模板全部改用新令牌；移除/上移/下移按钮改用 `AppIconButtonStyle`；空态改为 SymbolIcon + 新文本样式。
- 同步调整 `QueuePage.xaml.cs`：tab 高亮改用 `AppAccentWeakBrush`；清空确认弹窗不再强制深色主题。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/queue-redesign.png`。

## 第 5 轮（下载管理 + 歌单迁移）

- **下载管理**重写：标题/刷新、三张统计卡（全部任务/进行中/已完成）、设置卡（下载位置/已用空间/下载限速/并发任务）、任务列表卡（图标/文件名/大小/已完成徽标/打开/删除）、空态卡、打开下载目录按钮；全部改用新令牌。
- **歌单**重写：标题 + 刷新/新建歌单；新建歌单行；左侧「我的收藏夹」摘要卡（收藏/最近播放入口），右侧歌单货架列表（首字徽标/名称/歌曲数/更多菜单）+ 空态 + 状态提示；保留 `CreateGlyph`、`CreateRow`、`NameBox` 等代码后置引用。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/downloads-redesign.png`、`artifacts/playlist-redesign.png`。

## 第 6 轮（设置页迁移）

- 设置 Hub 页统一到新设计：去掉旧返回按钮与「安卓横屏」窄头，标题/副标题改用 `AppPageTitleStyle` / `AppPageSubtitleStyle`。
- 分组卡片改用 `AppSurfaceSolidBrush` + `AppBorderBrush` + 圆角 12；分区标题改用 `AppNavLabelStyle`。
- 每行图标底改为 `AppAccentWeakBrush`、图标 `AppAccentStrongBrush`；行标题/描述改用 `AppTextPrimaryBrush` / `AppTextTertiaryBrush`；分隔线改用 `AppDividerBrush`。
- 保留全部子页入口（外观/桌面歌词/本地音乐/远程/网络同步/下载/插件/歌词规则/AI/通用/备份/诊断/关于）与命令。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/settings-redesign.png`。

## 第 7 轮（正在播放迁移，P0 完成）

- 重排 `NowPlayingPage.xaml` 主区域（弹层不动）：
  - **左栏**：标题/艺人 → 360 圆角封面（保留交叉淡入与黑胶占位）→ 自绘进度条（强调色填充/圆点）→ 控制行（收藏/上一首/强调色圆形播放/下一首/循环/更多）。
  - **右栏**：队列/睡眠定时/收起工具行 → 歌词卡片（整首歌词 + 逐字卡拉OK + 空歌词提示）→ 「接下来播放」卡（队列数 + 打开队列）。
- 页面底色改为浅色玻璃渐变；文字/图标全部改用 `App*` 令牌；播放键为强调色圆形按钮。
- 保留队列弹层、睡眠定时弹层、更多菜单弹层及其全部命名控件与代码后置引用。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/nowplaying-redesign.png`。
- **P0（发现 / 音乐库 / 正在播放 / 设置）全部完成。**

## 第 8 轮（远程音源 + 聆听统计迁移）

- **远程音源**：去掉返回按钮，标题/副标题改用新页面样式；状态卡、连接列表行、新建连接表单卡统一 `AppSurfaceSolidBrush` / `AppBorderBrush` / 圆角 12；协议徽标改 `AppAccentWeakBrush`；按钮改用主/次按钮样式；保留全部表单字段、命名控件与测试/导入/补全/编辑/启用/删除行为。
- **聆听统计**：标题/区间改用新页面样式；四张指标卡、趋势卡、时段分布卡、常听歌曲/艺人卡统一新令牌；柱状图改 `AppAccentBrush`；区间切换按钮改次按钮样式。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/remote-redesign.png`、`artifacts/stats-redesign.png`。

## 第 9 轮（P1 页面批量令牌迁移）

一次性把剩余 P1 页面从旧画刷迁移到新设计令牌（结构保留，后续可再精修布局）：

| 页面 | 迁移内容 |
| --- | --- |
| 在线音乐 `NeteasePage` | 卡片表面/边框、文本三级、主/次按钮、强调色 |
| 批量处理 `BatchPage` | 同上 + 圆角 22→12、页面内边距统一 |
| 歌曲工具 `SongToolsPage` | 按钮样式、强调色 |
| AI 助手 `AssistantPage` | 文本/强调色 |
| 歌曲详情 `SongDetailPage` | 文本/按钮/图标按钮 |
| 资料库详情 `LibraryDetailPage` | 文本/按钮/强调色 |
| 备份与恢复 `BackupPage` | 卡片、文本、按钮 |

- 统一替换：`GlassPanelBrush→AppSurfaceSolidBrush`、`LineBrush→AppBorderBrush`、`TextPrimary/Secondary/TertiaryBrush→App*`、`PillButton→AppSecondaryButtonStyle`、`IconButton→AppIconButtonStyle`、`#FF8A8A→AppDangerBrush`。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/netease-redesign.png`、`artifacts/batch-redesign.png`。

## 第 10 轮（全局搜索接线 + 全屏歌词迁移）

- **标题栏全局搜索**：
  - `Ctrl+K` 聚焦标题栏搜索框（`KeyboardAccelerator`）。
  - 输入关键词按 `Enter` → 导航到发现页，自动打开搜索浮层并填入关键词（`ShellWindow` 里暂存 `_pendingSearchQuery`，在 `ContentFrame.Navigated` 后调用 `DiscoverViewModel.SetQuery` + `ToggleSearchCommand`）。
  - 通过 UIA 实测：输入「薛之谦」回车后进入发现搜索态，本地艺人/专辑与网易云在线结果均正常显示。
- **全屏歌词**：深色页保留，头部按钮/封面/文字层级重新整理（图标按钮白色半透明胶囊、封面 64 圆角 16、标题 24、副行白色透明度），底部时间/返回按钮统一；保留逐字歌词、翻译/罗马音、点击跳转、滚动跟随。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/fulllyrics-redesign.png`、`artifacts/global-search-2.png`。

## 第 11 轮（全局播放条进度 + 桌面歌词微调）

- **全局播放条**：把只读 `ProgressBar` 换成可交互 `Slider`（时间两端保留），松手即 `SeekTo`；`ShellViewModel` 新增 `SeekTo(double)` 透传到播放服务；滑块随播放位置自动更新。
- **桌面歌词**：播放/暂停键改为半透明圆角按钮，拖拽条与文字层级微调（保留锁定提示、拖动换算、点击穿透逻辑）。
- 清理了迭代过程中产生的未使用字段，构建恢复 **0 警告**。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/playerbar-seek-after.png`。

## 第 12 轮（搜索浮层样式统一）

- 发现页搜索浮层从旧玻璃样式迁移到新令牌：返回按钮改 34px 圆形表面按钮，搜索框改表面色 + 边框 + 圆角 10，分区标题/结果行/在线结果行统一 `AppSurfaceSunkenBrush`、`AppText*` 文本层级。
- 删除已废弃的旧 `HeroTemplate`（含 `PillButton` 等旧引用），推荐/搜索结果模板全部改用新令牌。
- 标题栏全局搜索补齐：进入发现搜索态后把关键词写回搜索框并聚焦（`DiscoverPage.FocusSearch`），搜索框显示「薛之谦」并可一键清空。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/search-overlay-restyle-2.png`。

## 第 13 轮（在线音乐布局重构）

- `NeteasePage` 从「单列长表单」重构为桌面双栏：
  - **左栏**：账号/登录卡（Cookie 登录、手机号+密码、验证码）、私人 FM 卡（漫游模式、音质、喜欢、下载、当前曲目）、歌单卡（列表 + 导入/打开 + 提示）。
  - **右栏**：搜索卡（歌曲/歌单/私人 FM + 歌单链接导入）与在线歌曲卡（列表 + 播放 + 说明）。
- 所有命名控件（CookieBox/PhoneBox/PasswordBox/SmsBox/SearchBox/PlaylistLinkBox/FM 模式 ComboBox）与事件处理器保持原样，功能不变。
- 列表行改为新令牌卡片式行（封面/标题/艺人/专辑/徽标/时长/播放），`ListViewItem` 容器圆角 8。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/netease-restructure.png`。

## 第 14 轮（批量处理布局重构）

- `BatchPage` 选歌界面从单列长表单重构为桌面双栏：
  - **左栏**：搜索框 + 全选当前/清空选择 + 歌曲选择列表（勾选圆点、标题/副标题、远程徽标）。
  - **右栏**：操作 chips（匹配歌词/封面/元数据、批量改标签、歌词格式转换、重命名、ReplayGain）、歌词格式 chips、重命名模板、标签编辑/清空字段、覆盖已有、底部「开始处理」主按钮。
- 任务视图同步改为卡片式：标题/清理已完成/返回选歌、任务卡（操作/状态/计数/进度/逐首结果）、最近逐首结果面板。
- 保留全部绑定与事件（`SongPickList`、`OnSongPickClick`、`OnOperationClick`、`OnLyricsFormatClick`、`OnOverwriteClick` 等）。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/batch-restructure.png`。

## 第 15 轮（AI 助手页精修）

- `AssistantPage` 聊天界面统一到新设计：
  - 助手气泡改 `AppSurfaceSunkenBrush` + `AppBorderBrush`；用户气泡保持强调色但文字改白色（原深色文字对比不足）。
  - 气泡最大宽度放宽到 460/420，适配桌面宽屏。
  - 附件按钮 / 输入框 / 停止按钮改表面色 + 边框；发送按钮保持强调色 + 白色文字。
  - 歌曲卡片、加载更早按钮、思考中/推理文本等全部改用新令牌。
- 保留全部聊天行为：发送/停止、附件、朗读、复制、重新生成、歌曲卡片播放、外链打开、历史加载。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/assistant-restyle.png`。

## 第 16 轮（详情页迁移）

- **资料库详情（专辑/艺人）**：`LibraryDetailPage` 剩余旧半透明白底全部换成 `AppSurfaceSunkenBrush` / `AppAccentWeakBrush`；通过「音乐库 → 专辑筛选 → 点专辑」实测进入详情页，头部（封面/标题/艺人链接/加入歌单/播放全部）与歌曲列表显示正常。
- **歌曲详情**：`SongDetailPage` 三栏（封面 / 歌词 / 元信息）旧白底与浅色边框全部换成新令牌，封面圆角框改强调弱色 + 表面色；标题去掉 Georgia 字体，改为 18 号系统字体；元信息卡、来源/格式/时长胶囊、分隔线统一。
- 音乐库筛选按钮补充 `AutomationProperties.Name`（全部歌曲/我的收藏/最近播放/专辑筛选/艺人筛选），便于自动化与无障碍。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/library-detail-restyle.png`。

## 第 17 轮（主题一致性 + 设置子页迁移 + 页面过渡）

- **深色页面标题栏一致性**：`ApplyShellTheme` 在全屏歌词等深色页时把标题栏背景切为深色实底（`#E60B0C10`），品牌/搜索/窗口按钮在深色底上可读；普通页面仍保持透明亚克力。
- **页面过渡**：`ContentFrame.ContentTransitions` 启用 `NavigationThemeTransition`，切换导航时页面淡入/滑动更自然。
- **设置子页批量迁移**：`SettingsSectionPage`（外观/音源/插件/歌词规则/AI/通用/备份/诊断/关于等所有子页）旧画刷一次性迁移到新令牌（26 处卡片/分隔线、39 处按钮、百余处文本颜色），圆角 22→12。
- 设置 Hub 各入口补充 `AutomationProperties.Name`（外观/桌面歌词/本地音乐/远程音乐/网络同步/下载管理/插件/歌词规则/Yuki 与 AI/通用/备份/诊断/关于），并实测进入「外观」子页验证。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/settings-appearance-restyle.png`、`artifacts/fulllyrics-dark-titlebar.png`。

## 第 18 轮（全量页面巡检 + 深色主题修正）

- **浅色巡检**：逐页截图 13 个页面（发现/音乐库/队列/下载/统计/在线/远程/批量/工具/AI 助手/设置/歌单/正在播放），发现并修复「歌曲工具」页残留的深色硬编码（`#171C2A` 等 10 类颜色全部换新令牌）。
- **深色巡检**：修复正在播放页在深色主题下歌词卡/页面底色仍为浅色的问题 —— 新增主题化画刷 `AppLyricsCardBrush` 与渐变 `AppNowPlayingBackgroundBrush`，由 `ApplyShellTheme` 随明暗主题切换；深色下页面渐变、歌词卡、文字全部正确。
- 巡检确认：发现/音乐库/设置/AI 助手/在线音乐等页面在深色主题下颜色层级正常。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/audit-*.png`（浅色全页）、`artifacts/audit-discover-dark.png`、`artifacts/audit-library-dark.png`、`artifacts/audit-settings-dark.png`、`artifacts/audit-nowplaying-dark-2.png`。

## 第 19 轮（歌曲详情入口接线）

- 正在播放页「更多」菜单新增「查看歌曲信息」入口（放在播放设置区，始终可见），点击进入三栏歌曲详情页。
- `NowPlayingViewModel` 新增 `OpenSongDetail()`：校验 SongId 后导航 `AppRoute.SongDetail`；`NowPlayingPage` 增加对应菜单处理器并关闭弹层。
- 菜单行补充 `AutomationProperties.Name`，用 UIA 实测：正在播放 → 歌曲菜单 → 查看歌曲信息 → 三栏详情页（封面 / 歌词 / 歌曲信息）正常渲染。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/songdetail-page.png`。

## 第 20 轮（歌曲工具页布局重构）

- `SongToolsPage` 从「标题挤在左栏顶部 + 250px 窄卡」重构为：
  - 顶部通栏页头：返回按钮 + 动态标题（歌词匹配/封面匹配/元数据）+ 副标题，使用新页面标题样式。
  - 下方双栏：左侧 300px 歌曲卡（240 封面 + 标题/艺人 + 分享/歌词视频导出与进度）；右侧歌词/封面/元数据面板占满剩余宽度。
- 保留全部绑定与事件（选择 .lrc、写入侧车/内嵌、在线搜索、候选写入、封面选择/写入、标签编辑/写入、歌词视频导出等）。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/tools-restructure.png`。

## 第 21 轮（无封面首字占位）

- 新增两个转换器：`FirstCharConverter`（取标题/名称首个字符，空则 `?`）与 `StringEmptyToVisibilityConverter`（封面路径为空时可见），并在 `App.xaml` 注册。
- 发现页全部封面模板（Hero、为你推荐歌曲/专辑/艺人卡、搜索推荐卡）加首字占位：无封面时在圆角/圆形底上显示首字，不再是空白灰块。
- 实测：搜索「薛之谦」时，艺人卡显示「薛」、专辑卡显示「几」，在线结果与本地结果混排正常。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/cover-fallback.png`。

## 第 22 轮（列表/详情页封面占位扩展）

- 首字占位从发现页扩展到其余主要列表与详情：
  - 音乐库：歌曲 / 专辑 / 艺人三套行模板
  - 播放队列：队列行模板
  - 歌单详情：歌曲行模板
  - 资料库详情：84px 头部封面（专辑/艺人标题首字）+ 专辑/歌曲行模板
- 所有占位都基于 `FirstChar` + `StringEmptyToVisibility` 两个转换器，无封面时显示首字，不再空白。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/library-fallback-check.png`（音乐库行渲染正常）。

## 第 23 轮（Shell 细节打磨）

- 标题栏搜索：占位文案缩短为「搜索…」，不再被右侧 `Ctrl K` 徽标压住；点击搜索框任意位置即可聚焦；`Esc` 清空关键词。
- 全局播放条：封面增加首字占位（无封面时显示歌名首字），与列表/详情页占位规则一致。
- 设置页：左右两栏滚动区底部补 16px 内边距，最底部「关于」入口不再贴边/被裁切。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/shell-polish.png`。

## 第 24 轮（正在播放弹层令牌化）

- 正在播放页的「更多 / 睡眠定时 / 队列」弹层从旧玻璃样式迁移到新令牌：
  - 面板底色 `SheetGlassBrush` → 主题化 `AppSurfaceBrush`（明暗自动跟随），边框/把手改 `AppBorderBrush` / `AppBorderStrongBrush`。
  - 文本三级、强调色、按钮（Pill/Icon）与图标底色 `#12000000` 全部改用 `App*` 令牌。
- 实测浅色主题下「更多」弹层为浅色玻璃，与页面/侧边栏风格一致（此前为深色面板）。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/nowplaying-menu-restyle.png`。

## 第 25 轮（正在播放「更多」弹层精修）

- 「更多」弹层从整宽底部抽屉改为**居中对话框卡片**：560px 宽、圆角 16、垂直居中，与睡眠定时/分享弹层风格统一。
- 修复「收藏」快捷按钮不可见问题：`SyncMoreMenu` 里旧的手写颜色（浅色面板上近白色文字/背景）改为主题化 `AppAccentWeakBrush` / `AppSurfaceSunkenBrush`，收藏图标与文字恢复可见。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/nowplaying-menu-centered-2.png`。

## 第 26 轮（队列弹层居中 + 主题感知转换器）

- **队列弹层**：从整宽底部抽屉改为居中对话框（720px、圆角 16），与「更多 / 睡眠定时」一致；弹层底色新增 `AppDialogBrush`（浅色 #F7FFFFFF / 深色 #F21A1F2A），内容不再透出底层页面。
- **主题感知转换器**：`QueueTitleBrush` / `FavoriteBrush` / `BoolToChipBrush` 三个转换器原本写死近白色，在浅色面板上导致文字不可见；改为从 `Application.Current.Resources` 读取 `App*` 令牌（当前歌曲用强调色、普通行用主文本色、chip 用强调弱色/表面色）。
- 同步把睡眠定时 / 分享弹层底色也切到 `AppDialogBrush`。
- 实测：队列弹层标题全部清晰可读（当前歌曲强调色、其余主文本色），行/按钮布局正常。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/queue-sheet-centered-3.png`。

## 第 27 轮（分享弹层居中 + 侧边栏微动效）

- **分享弹层**：从底部抽屉改为居中对话框（640px、圆角 16、`AppDialogBrush` 底），左侧歌词图片预览 + 右侧三个分享动作（分享高光歌词 / 分享歌词视频 / 系统分享）。
- **侧边栏微动效**：导航项模板加入 `ScaleTransform`，悬停放大 1.02、按下缩小 0.99，配合原有悬停底色形成轻量反馈。
- 实测：正在播放 → 歌曲菜单 → 分享，弹层居中且预览/动作行显示正常。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/share-sheet-centered.png`。

## 第 28 轮（歌单详情迁移 + 死样式清理）

- **歌单详情页**重写：返回按钮 / 首字封面 / 标题与歌曲数 / 播放全部；列表卡片 + 新行模板（封面首字占位、标题/艺人、专辑、时长、收藏、移除）；空态与状态提示全部改用新令牌。
- **死样式清理**：删除未引用的 `RailTabButton`（发现页）与 `PlayerToolButton`（正在播放页）样式。
- 歌单页按钮补充 `AutomationProperties.Name`（刷新歌单 / 新建歌单 / 新建），并用 UIA 实测：新建「测试歌单」→ 点击进入详情 → 空态与头部渲染正常。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/playlist-detail-redesign-3.png`。

## 第 29 轮（旧设计系统收尾清理）

- 迁移最后残留：`LibraryHubPage` 旧画刷 → 新令牌；`KaraokeTextBlock` 默认前景改 `AppTextPrimaryBrush`。
- `NowPlayingPage` 代码后置里的旧资源键（`TextPrimaryBrush/TextSecondaryBrush/AccentBrush`）全部换成 `App*` 令牌。
- 从 `App.xaml` 删除已无引用的旧资源：`AppBackgroundBrush / TextPrimaryBrush / TextSecondaryBrush / TextTertiaryBrush / AccentBrush / LineBrush / GlassPanelBrush / GlassRailBrush / TitleBarBrush / ContentSheetBrush`，以及 `CaptionButton / IconButton / PillButton / NavButton` 四个旧样式。
- 从 `ShellWindow.ApplyShellTheme` 删除对应的旧画刷/渐变更新代码。
- 全仓 XAML 已无任何旧设计令牌引用；启动冒烟 + 截图确认无崩溃、无资源缺失。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/cleanup-smoke.png`。

## 第 30 轮（播放条微交互）

- 全局播放条封面：悬停放大 1.06、移出还原，并补「打开正在播放」提示；点击仍进入正在播放页。
- 播放/暂停主按钮：悬停放大 1.06，移出还原，强调色圆形按钮反馈更明显。
- 两处均用 `ScaleTransform` + PointerEntered/Exited，无动画库依赖，性能开销可忽略。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/player-hover-smoke.png`（冒烟启动正常）。

## 第 31 轮（全量终检截图集）

逐页截取 13 个主页面（`artifacts/final-*.png`），作为当前 UI 状态基线：

| 页面 | 截图 | 状态 |
| --- | --- | --- |
| 发现 | `final-discover.png` | ✅ Hero + 快捷入口 + 推荐网格 |
| 音乐库 | `final-library.png` | ✅ 筛选栏 + 表格 |
| 播放队列 | `final-queue.png` | ✅ 双 tab + 行操作 |
| 下载管理 | `final-downloads.png` | ✅ 统计卡 + 任务列表 |
| 聆听统计 | `final-stats.png` | ✅ 指标卡 + 趋势/时段 |
| 在线音乐 | `final-online.png` | ✅ 双栏登录/搜索/列表 |
| 远程音源 | `final-remote.png` | ✅ 连接列表 + 表单 |
| 批量处理 | `final-batch.png` | ✅ 选歌 + 操作参数双栏 |
| 歌曲工具 | `final-tools.png` | ✅ 页头 + 双栏 |
| AI 助手 | `final-assistant.png` | ✅ 聊天气泡 + 输入区 |
| 设置 | `final-settings.png` | ✅ 双栏分组卡片 |
| 歌单 | `final-playlists.png` | ✅ 收藏摘要 + 歌单货架 |
| 正在播放 | `final-nowplaying.png` | ✅ 封面/歌词/控制双栏 |

此外已覆盖：歌曲详情、专辑/艺人详情、歌单详情、全屏歌词、桌面歌词、搜索浮层、标题栏全局搜索、明暗主题与页面过渡。

## 第 32 轮（搜索浮层细化）

- 搜索浮层新增「歌曲」分区标题（`AppNavLabelStyle`），本地歌曲结果与艺人/专辑/在线音乐分区层次一致。
- 搜索框支持 `Esc` 直接关闭浮层（清空关键词并返回浏览态）。
- 搜索框补充 `AutomationProperties.Name`，便于读屏与自动化测试。
- 实测：标题栏输入「Aimer」回车 → 浮层展示艺人（首字占位 A）/ 专辑（A）/ 在线音乐列表。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/search-overlay-polish.png`。

## 第 33 轮（桌面歌词主题联动 + 正在播放导航回归修复）

- **修复严重回归**：第 28 轮清理时把 `NowPlayingPage.xaml.cs` 的页面级资源查找改成了 `Resources["App*"]`，但 `App*` 令牌在 App 级资源里，页面级 `Resources[...]` 查不到 → 打开正在播放页抛 `XamlParseException`（表现为点导航无反应）。改为 `Application.Current.Resources["App*"]`，正在播放页恢复正常。
- **桌面歌词主题联动**：浅色主题下自动切换为浅色半透明底 + 深色歌词/标题/图标/播放按钮（默认白色歌词会换成深色），深色主题保持原样；主题切换后实时刷新。
- 正在播放「更多」菜单补充 `AutomationProperties.Name`（添加到歌单 / 睡眠定时 / 音效均衡器 / 桌面歌词 / 全屏歌词 / 查看艺人），便于读屏与自动化。
- 导航服务加异常追踪（`Navigate ... failed` 写入 trace.log），便于后续定位页面加载问题。
- 实测：浅色主题下桌面歌词可读性正常（截图 `artifacts/desktop-lyrics-light-2.png`），正在播放页导航恢复正常。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿。

## 第 34 轮（深色主题终检 + 正在播放深色渐变修复）

- 深色主题逐页终检（发现 / 音乐库 / 正在播放），发现**正在播放页深色背景仍是浅色渐变**（`AppNowPlayingBackgroundBrush` 只在 XAML 里定义了浅色值，`ApplyShellTheme` 没有更新它）。
- 修复：`ApplyShellTheme` 中新增 `SetGradient("AppNowPlayingBackgroundBrush", ...)`，深色用 `#8C12161F → #73161A26 → #661A1F2C`，浅色保持原白色渐变。
- 终检截图：`audit3-dark-discover.png`、`audit3-dark-library.png`、`audit4-dark-nowplaying.png`，深色下背景/歌词卡/文字对比度正常。
- 顺带确认 UIA 多窗口场景（桌面歌词窗口与主窗口同 PID）需按窗口名取主窗口，测试脚本已按此修正。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿。

## 目标完成评估（19 页覆盖）

| # | Demo 页面 | 实现 | 状态 | 证据 |
| --- | --- | --- | --- | --- |
| 1 | 发现 | `DiscoverPage` | ✅ | `final-discover.png` |
| 2 | 音乐库 | `LibraryPage` | ✅ | `final-library.png` |
| 3 | 正在播放 | `NowPlayingPage` | ✅ | `final-nowplaying.png` / `audit4-dark-nowplaying.png` |
| 4 | 设置 | `SettingsPage` + `SettingsSectionPage`（13 个子页） | ✅ | `final-settings-light.png` |
| 5 | 播放队列 | `QueuePage` + 正在播放队列弹层 | ✅ | `final-queue.png` / `queue-sheet-centered-3.png` |
| 6 | 下载管理 | `DownloadsPage` | ✅ | `final-downloads.png` |
| 7 | 插件 | `SettingsSectionPage`「歌词源插件」 | ✅（设置子页形式） | `final-plugins.png` |
| 8 | 批量处理 | `BatchPage` | ✅ | `final-batch.png` |
| 9 | 歌曲工具 | `SongToolsPage` | ✅ | `final-tools.png` |
| 10 | 聆听统计 | `StatsPage` | ✅ | `final-stats.png` |
| 11 | 在线音乐 | `NeteasePage` | ✅ | `final-online.png` |
| 12 | 远程音源 | `RemotePage` | ✅ | `final-remote.png` |
| 13 | 搜索 | 标题栏全局搜索 + 发现页搜索浮层 | ✅（浮层形式） | `search-overlay-polish.png` |
| 14 | 歌单 | `PlaylistPage` + `PlaylistDetailPage` | ✅ | `final-playlists.png` / `playlist-detail-redesign-3.png` |
| 15 | 歌曲详情 | `SongDetailPage` | ✅ | `songdetail-page.png` |
| 16 | 关于 | `SettingsSectionPage`「关于」 | ✅（设置子页形式） | `final-about.png` |
| 17 | 全屏歌词 | `FullLyricsPage` | ✅ | `final-fulllyrics.png` / `fulllyrics-redesign.png` |
| 18 | 桌面歌词 | `DesktopLyricsWindow`（含明暗主题联动） | ✅ | `desktop-lyrics-light-2.png` |
| 19 | 明暗主题与动效 | `ShellWindow.ApplyShellTheme` + 导航/播放条微动效 + 页面过渡 | ✅ | `audit3-dark-*.png` / `audit4-dark-nowplaying.png` |

**设计系统**：`Styles/FluentDesign.xaml` 统一提供颜色 / 文本 / 按钮 / 导航 / 卡片 / 搜索框 / 播放条令牌与样式，全仓 XAML 已无旧设计令牌引用。
**Shell**：标题栏（品牌 + 全局搜索 + 主题 + 窗口按钮）、252px 分组侧边栏、内容卡片、全局播放条全部重写。
**验证**：`dotnet build CatClawMusic.Windows.slnx -c Debug -p:SkipMvvmGate=true` 0 警告 0 错误；`dotnet test CatClawMusic.Tests` 1261/1261 通过；浅色/深色逐页截图。

**适配说明（与 Demo 的差异）**：
- 插件 / 关于 / 外观 / 诊断等按原应用结构落在「设置」子页，而不是独立顶级页面；视觉与令牌已统一。
- 搜索采用「标题栏全局搜索 + 发现页浮层」，没有单独的 SearchPage 路由（原应用结构如此）。
- `LibraryHubPage` 为旧资料库入口，导航已直接进入 `LibraryPage`，该页暂留作兼容路由。
- 部分二级页（`BackupPage`、`SettingsSectionPage` 内若干表单）以令牌迁移为主，未做逐像素重构。

## 已知问题（下轮修）

1. 侧边栏在 720px 高度下「工具」组需要滚动才能看全（AI 助手被折叠），需要压缩行高或分组折叠。
2. 各业务页面仍是旧设计（在内容卡里显示），需按 Demo 逐页重写：先 P0 的发现/音乐库/正在播放/设置。
3. 标题栏搜索框仅占位（Ctrl+K 未接全局搜索页）。
4. 播放条进度条视觉偏细、无拖动交互（当前只读绑定）。
5. 旧画刷与旧页面耦合较多，逐页迁移时同步删除旧样式。

## 下一轮计划

1. 目标收尾评估：确认 19 页覆盖情况并整理最终交付说明。
2. 全量页面终检补齐（深色设置页等）。
3. 可选：LibraryHubPage 归并或接入入口。
4. 可选：导航/播放条动效统一 review。

## 毛玻璃修复（Mica + AcrylicBrush）

按 [Apply Mica or Acrylic materials](https://learn.microsoft.com/windows/apps/develop/ui/system-backdrops) 与 [Acrylic material](https://learn.microsoft.com/windows/apps/design/style/acrylic) 调整材质用法：

- 窗口底板改为 `MicaBackdrop`（文档推荐的 Win11 基础层材质）；不支持时退回 `DesktopAcrylicBackdrop`，再退回纯色。原先自绘的 `ThinAcrylicBackdrop` 已删除（其控制器配置在 `AddSystemBackdropTarget` 之前设置，且 `Kind` 从未设为 Thin）。
- 侧栏 `AppSidebarBrush`、播放条 `AppPlayerBarBrush` 改为 `AcrylicBrush`（in-app acrylic），`ApplyShellTheme` 统一更新 `TintColor / TintOpacity / TintLuminosityOpacity / FallbackColor`。
- 内容卡 `AppSurfaceBrush` 由 `#E8FFFFFF` 降到 `#E0FFFFFF`，让 Mica 底板透出一点层次；内容主体仍保持高不透明度以保证可读性。
- 移除已无代码引用的 `LiquidGlass`、`SkiaSharp.Views.WinUI`、`System.Drawing.Common` 依赖。

> **环境提醒**：RDP 远程会话 + 虚拟显卡（本次验证机为 QEMU + GameViewer/Remote Display Adapter）下，Windows 会禁用 Mica/Acrylic（实测系统「设置」应用的 `DWMWA_SYSTEMBACKDROP_TYPE` 也是 NONE，界面为纯色）。该环境只能看到 `FallbackColor`，材质观感需在真机验证。

