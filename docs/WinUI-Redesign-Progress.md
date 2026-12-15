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

## 毛玻璃（System Backdrop）说明与修复

- 应用按官方文档设置 `SystemBackdrop`：Mica → DesktopAcrylic → 纯色回退；日志可看到 `Backdrop: Mica`。
- **问题主因**：窗口内容本身几乎不透明 —— 内容卡 88% 白、侧栏/播放条 Acrylic 的 FallbackColor 是全白，且 Shell 没有 Demo 里的 ambient 渐变底；即使系统 Mica 生效，视觉上也被白底盖住，看起来是「平的」。
- 修复：按 HTML Demo 补回 **ambient 背景层** 并让面板半透明：
  - 新增 `AppShellBackgroundBrush`：浅色 `#F4F7FF → #EEF1F7 → #EDF7F5`，深色 `#151A26 → #0D1017 → #10191C`，`ApplyShellTheme` 同步切换；
  - `AppSurfaceBrush` 透明度对齐 Demo（约 78% 白）；侧栏 / 播放条 Acrylic 的 `FallbackColor` 改为半透明（系统材质不可用时也能透出 ambient 渐变，可用时再叠加真实模糊）；
  - 现在浅色 / 深色下都能看到「渐变底 + 玻璃面板」层次。
- 截图：`artifacts/ambient-light-pw.png`、`artifacts/ambient-dark-pw.png`。

## 删除暗色主题 + 实时毛玻璃

- **删除暗色主题**：移除标题栏主题切换按钮、`_manualDark` / `_darkPage` 状态与 `OnToggleTheme`，`ApplyShellTheme` 固定浅色（`bool dark = false`）；应用只保留浅色 UI。
- **实时毛玻璃（去掉静态壁纸）**：删除 `WallpaperBackdrop` / `ApplyWallpaperBackdrop` / `GetDesktopWallpaperPath`，恢复系统 `SystemBackdrop`（Mica → DesktopAcrylic）作为实时底板；窗口透明区域会实时显示窗口后方的桌面内容（会随窗口移动/后方内容变化刷新）。
- 玻璃面板透明度回调到可读区间：侧栏 Tint 0.10 / Lum 0.18、播放条 0.12 / 0.20、内容卡 0.22 / 0.35、页面卡片 0.18 / 0.30，Fallback 约 40% 白；`AmbientLayer` 8% 薄霜。
- 验证：build 0 警告 0 错误、测试 1261/1261 全绿；截图 `artifacts/light-only-glass.png`（标题栏已无主题按钮）。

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


## 对齐 Android 端重写：图标复用 + 图标栏 + Android 调色板

### 图标：直接复用 Android `res/drawable/ic_*.xml`

- 新增 `Controls/AppIcon.cs`：自定义矢量图标控件，支持 **多路径 / 填充或描边 / 任意 viewport（24、1024、1280×1024）/ Fill+Stroke 叠加**，颜色跟随 `Foreground`。
- 新增 `Controls/AppIconData.g.cs`（由 Android drawable 自动生成，70 个图标，含 viewport 与 stroke 参数），不再手写 Fluent 字形。
- 全量替换 WinUI 22 个页面/控件的 219 处 `SymbolIcon` / `FontIcon`：
  - 静态图标 → `<controls:AppIcon Icon="android_icon_name" />`
  - 动态图标（播放/暂停、收藏、播放模式、创建按钮、桌面歌词）改为绑定返回 Android 图标名的转换器 / 代码赋值；
  - 仅窗口标题栏最小化/最大化/关闭保留系统 `FontIcon`（Windows 标准窗口按钮）。
- 语义映射对齐 Android：正在播放→`play`、发现→`home`、歌单→`playlist`、音乐库→`library`、队列→`playlist`、设置行→`nav_*` 系列等。

### Shell：Android 横屏/桌面图标栏

- 侧栏 252px 文字导航 → **88px Android 图标栏**：播放 / 发现 / 歌单 / 音乐库 四个主标签（图标 + 小字），底部 更多（弹出二级入口菜单）/ 设置 / 账户头像。
- 二级页面（队列、全屏歌词、统计、在线、下载、远程、工具、批量、AI）收进「更多」弹出菜单，保持全部功能可达。
- `UpdateNavSelection` 改为仅驱动 4 个主标签 + 设置，队列/歌词高亮归入「播放」。

### 调色板：对齐 Android `CatClawTheme.light`

- 文本：`#4A3A44` / `#866B77` / `#A6949E`；主色 `#9FB4D9`；强调 `#6D80A8`（加深以保证浅底图标可读）；背景渐变 `#F7F8FC → #EFF2F9 → #E6EAF4`；边框/分隔/下沉层用暖文字色的低透明度。
- `FluentDesign.xaml` 与 `ShellWindow.ApplyShellTheme` 同步更新。

### 验证

- build 0 警告 0 错误；测试 1261/1261 通过。
- 截图：`artifacts/android-ui-discover.png`、`artifacts/android-ui-settings.png`、`artifacts/android-ui-library.png`。

### 待继续（页面级 Android 对齐）

- 发现页 Hero/推荐卡片、歌单页、播放页、音乐库页的布局细节仍是上一版 HTML Demo 语言，下一步按 Android `RedesignParts.kt` / `DiscoverScreens.kt` / `PlaylistScreen.kt` 逐页重排。
## 页面级 Android 对齐 · 第 1 轮：发现页 + 正在播放页

依据 Android 源码逐项核对：`DiscoverScreens.kt`（LandscapeDiscover / LandscapeHeroCard / LandscapeQuickTile / LandscapeRailPanel）、`SearchDiscoverParts.kt`（SongRailCard / RailAlbumCard / ArtistBubble）、`PlayingParts.kt`（LandscapeNowPlaying）、`PlayingScreen.kt`、`CatClawTheme.kt`。

### DiscoverPage（发现）重写

- 头部窄栏：`发现` 21 Bold + 1×15 竖线 + 问候语 12 secondary + 38px 圆形玻璃搜索钮。
- 左栏「每日推荐」满高主卡：封面铺满 + 竖向黑色渐变；左上玻璃药丸「每日推荐 · 按你的口味挑的」；左下 19 Bold 白字歌名 / 11.5 歌手 / 白色「播放全部」+ 半透明「换一批」胶囊按钮。
- 右栏第一排 4 个等宽 64 高**色相渐变快捷块**（Android 横屏 QUICK_* 色）：
  问问 Yuki（蓝 #7C9BE8 / spark）、随便听听（青 #5FBEAE / shuffle）、最多播放（紫 #9A8DD6 / rank）、我的收藏（琥珀 #D8AA6A / favorite）。
  34%→5% 线性渐变 + ink16% 边框 + r18；图标置于 24×24 r8 深色小方块内（14px）。
- 下方通栏货架：`推荐歌曲`（132→144 方卡、右下 26px 播放圆点）、`推荐专辑`、`推荐艺人`（圆形头像 + 首字占位），段头 16 Bold + `查看全部 ›`，固定卡宽横向滚动（不再用 UniformGridLayout 拉伸网格）。
- 搜索模式保留既有能力（历史 / 歌手 / 专辑 / 在线音乐 / 在线歌单 / 本地歌曲），仅同步配色与圆角。
- 旧的高饱和紫蓝 Hero 横幅、4 宫格拉伸卡全部移除。

### NowPlayingPage（正在播放）重写

- 采用 Android `LandscapeNowPlaying` 双栏：`Grid Padding=48,16,48,20 ColumnSpacing=32`，`1* : 1.15*`。
- 左栏：封面方形（上限 460，r28，0.5px 白 19% 描边、无投影），居中。
- 右栏自上而下：标题 28 SemiBold + 歌手 14；工具排（队列 playlist / 定时 timer / 收起 collapse，22px 图形 / 44 命中）；整首歌词列表（去玻璃卡，无边框；当前行 17 Bold、邻句 14@.75、其余 13@.35，沿用既有逐字卡拉 OK）；进度条（3px 轨、5px 圆点、11.5 时间）；控制行（高 72，顺序对齐 Android 横屏）：**收藏 | 上一首 | 播放/暂停（64 命中区 / 36 图形，无圆底）| 下一首 | 模式 | 更多**。
- 删除「接下来播放」卡片与歌词玻璃卡；播放键由主色圆底改为白色/墨色纯图标（浅色主题用 ink，适配当前全局浅色）。
- 页面背景改为 Android light 渐变（#F7F8FC → #EFF2F9 → #E6EAF4，带透明度让实时毛玻璃透出）；修复 skip_previous 路径在 WinUI 的解析（绝对坐标重写）。
- 队列/睡眠定时/更多菜单/分享等覆盖层保持原实现。

### 验证

- build 0 警告 0 错误；测试 1261/1261 通过。
- 截图：`artifacts/discover-v3.png`、`artifacts/nowplaying-v3.png`。

### 下一轮

- `PlaylistPage` → Android `PlaylistHomeV3`（统计行 / 云端入口 / 推荐货架 / 全部歌单行 + 筛选）；`PlaylistDetailPage` → `SongCollectionScreen` 宽屏 240 左信息列 + 右列表。
- `LibraryPage` → `LibraryScreen` 枢纽（4 统计格 + 4 入口格 + 资料库/工具分组 + 最近添加）；`LibraryDetailPage` 列表行改玻璃卡 + 40px 封面。
## 页面级 Android 对齐 · 第 2 轮：歌单页 + 音乐库列表

依据：`PlaylistHomeV3.kt`、`PlaylistLandscape.kt`、`PlaylistShelf.kt`、`PlaylistParts.kt`、`LibraryScreen.kt`、`LibraryListPage.kt`、`SongRowList.kt`、`SongCollectionScreen.kt`。

### PlaylistPage（我的歌单）重写

- 头部窄栏：`我的歌单` 21 Bold + 1×15 竖线 + 副标题 + 38px 玻璃圆钮（刷新 / 新建 `add`）。
- 新建行：玻璃 r18 输入框 + 主色「新建歌单」按钮（保留原有新建逻辑，`CreateGlyph` 在 add/close 间切换）。
- 四格入口（Android 统计格样式，ink@4.5% 底 + ink@8.5% 边、r16、高 58）：收藏（favorite → OpenFavorites）、最近播放（history → OpenRecent）、在线音乐（cloud → 新增 OpenOnline）、音乐库（library → 新增 OpenSongs）。
- `全部歌单 N 个歌单` 段头 + 右侧「点 ⋯ 管理歌单」提示。
- 歌单行：玻璃卡 r17、高 63、43px 圆角 12 首字封面（primary@16% 底）、标题 12.5 Medium、`我的创建` 徽标 + 首数、尾部 ⋯（原改名/删除菜单保留）。
- 空态玻璃卡 + 新建按钮；状态/错误提示保留。
- `PlaylistViewModel` 新增 `OpenOnline` / `OpenSongs` 命令。

### LibraryPage（音乐库列表）重写

- 头部改为 Android 窄栏：`音乐库` 21 Bold + 竖线 + 一行统计（首歌曲/首收藏/张专辑/位艺人）+ 38 玻璃刷新钮。
- 左筛选栏改为墨色玻璃 r20；图标对齐 Android：全部歌曲 `nav_lyrics`、我的收藏 `favorite`、最近播放 `history`、专辑 `nav_appearance`、艺人 `artist`。
- 歌曲行 → Android `SongList` 玻璃卡：r22、h≈60、40×40 r13 封面（primary@22% 底 + 首字）、标题 14 SemiBold、副标题 12 secondary；去掉专辑列和时长列；保留收藏（favorite/favorite_border）与加入歌单（add）两个桌面快捷按钮。
- 专辑/艺人行 → Android `InfoList` 玻璃卡：r20、44×44 r13/圆形封面、标题 14/14.5、尾部数量 + `arrow_forward`。
- 列表容器由 `AppSurfaceSolidBrush` 卡片改为透明（玻璃卡在行上）；空态、搜索、排序、来源切换逻辑未动。

### 验证

- build 0 警告 0 错误；测试 1261/1261 通过。
- 截图：`artifacts/playlist-v2.png`、`artifacts/library-v2.png`。
- 辅助脚本：`artifacts/ui-capture.ps1`（启动 + UIA 导航 + PrintWindow 截图）。

### 待继续

- `PlaylistDetailPage`、`LibraryDetailPage`（宽屏 240 左信息列 + 右列表 + `PlaylistSongRowUi` / 玻璃歌曲行）。
- `LibraryHubPage` / 音乐库首页枢纽（统计格 + 入口格 + 资料库/工具分组 + 最近添加）。
- 发现页专辑占位图改图标占位（当前首字占位）；NowPlaying 封面氛围底。
## 页面级 Android 对齐 · 第 3 轮：详情页 + 音乐库枢纽入口

依据：`SongCollectionScreen.kt`（宽屏 240 左信息列 + 右列表）、`PlaylistSongRowUi`、`LibraryScreen.kt`（枢纽）、`SongRowList.kt`。

### PlaylistDetailPage（歌单详情）重写

- 宽屏双栏：左 240 信息列 + 右列表。
- 左列：44 BackTile（玻璃 r14）+ 主色「播放全部」compact 胶囊；52 圆角 14 首字封面（primary@16% 底）+ 20 Bold 歌单名 + 首数；说明文字；状态/错误。
- 右列：Android `PlaylistSongRowUi`（透明行 r14、h 内边距 8/6、46 圆角 8 封面、14 标题、`歌手 · 专辑` 11 副标题、时长 11）；保留收藏（favorite）与移除（close）两个桌面操作；空态玻璃卡（icon `add` + 「这个歌单还没有歌」）。

### LibraryDetailPage（专辑 / 艺人详情）重写

- 宽屏双栏：左 240 信息列 + 右列表。
- 左列：BackTile + 播放全部 / 加入歌单 compact 胶囊；52 封面 + 20 Bold 标题 + 副标题（`By2 · 2008`）；查看艺人；艺人页的 歌曲/专辑 切换 chip。
- 右列：歌曲 → 玻璃卡 r22 行（40 封面、14/12 文本、收藏/加歌按钮）；专辑 → InfoList 玻璃行（44 封面、14.5 标题、首数 + arrow_forward）。
- 修复空态叠加：空态改为「Tab 匹配 + Count==0」双重条件，不再盖住已有歌曲行。

### 音乐库枢纽重新接入

- `ShellViewModel.OpenLibrary` 改为导航 `AppRoute.Library` → `LibraryHubPage`（原 Android LibraryScreen 横屏枢纽：统计格 613 歌曲 / 375 歌手 / 569 专辑 / 42.7 小时、入口格 全部歌曲/专辑/歌手/我喜欢的、音质分布、资料库分组、工具分组）。
- 音乐库列表 `LibraryPage` 头部新增 44 玻璃返回块（`OnBack` → `Frame.GoBack()`），从枢纽进入列表后可返回。
- 发现页专辑无封面时的首字占位改为 56px `album` 图标占位。

### 验证

- build 0 警告 0 错误；测试 1261/1261 通过。
- 截图：`artifacts/playlist-detail-v2.png`、`artifacts/library-detail-v3.png`、`artifacts/library-hub-v2.png`、`artifacts/library-list-v3.png`。

### 仍可继续

- 二级页面（Queue / FullLyrics / Downloads / Netease / Stats / Settings / Assistant / Remote / Batch / SongTools / SongDetail / Backup / DesktopLyrics）目前只换过图标与调色板，布局仍是旧版；可逐页按 Android 对齐。
- NowPlaying 的封面氛围底（Android CoverFlow 动态背景）与发现页视觉动效。
## 页面级 Android 对齐 · 第 4 轮：队列页 + 全屏歌词

依据：`QueueScreen.kt`、`FullLyricsScreen.kt`（Android 队列底部弹层 / 全屏歌词；Windows 以独立页面承载同样结构）。

### QueuePage（播放队列）重写

- 头部窄栏：`播放队列` 21 Bold + 竖线 + 共 N 首提示 + danger 清空队列。
- 当前播放 / 历史播放两 tab（17 Bold，选中由代码给背景）；历史 tab 隐藏清空/模式。
- 队列行 → Android 队列玻璃行：r16、高 60、38 r11 封面（无图为 1 起序号，当前行叠 play 徽标）、14 标题（当前行加粗）、12 歌手、时长 11；保留移除（close）与上移/下移（chevron 旋转 ±90°）。
- 底部新增 52 高玻璃模式条（r18）：模式图标 + 文案 + 「点击切换」→ 原 QueueModeButton。
- 空态改用玻璃卡（`playlist` / `history` 图标），去外层大卡片容器。

### FullLyricsPage（全屏歌词）重写

- 改为 Android 横屏版式：左 380px 方封面（r28、0.5px 白边、无图首字占位）+ 右整词列。
- 右列：标题 28 SemiBold + 歌手 14 白 80% + 44 玻璃圆钮（播放/暂停、返回）；整首歌词（当前行 1.25× 概念：24 SemiBold，`BoolToOpacity` 保留 Android 的 1 / 0.35 层级）；罗马音/翻译次级行；底部时间 00:00 / 04:44 + 「点歌词跳转」。
- 保留 `KaraokeTextBlock` 逐字填充与点击 seek、自动滚动到当前句。
- 说明：部分本地封面 JPG 自带上下白边（如 `song-89.jpg` 3000×3000 内含白边），属资源本身；页面按 1:1 展示，不做额外裁切。

### 验证

- build 0 警告 0 错误；测试 1261/1261 通过。
- 截图：`artifacts/queue-v2.png`、`artifacts/full-lyrics-final.png`（实际运行：更多 → 播放队列 / 全屏歌词）。

### 仍可继续

- Downloads / Netease / Stats / Remote / Batch / SongTools / SongDetail / Assistant / Settings / Backup / DesktopLyrics 的布局仍为旧版（仅图标/调色板已统一）。
## 页面级 Android 对齐 · 第 5 轮：下载管理 + 听歌统计 + 远程音乐服务

### DownloadsPage（下载管理）

依据 `DownloadsScreen.kt`（Windows 侧只有"已完成文件"数据，按现有数据做无伪造的降级映射）：

- 头部窄栏：`下载管理` 21 Bold + 竖线 + 副标题 + 「打开下载目录」ghost 按钮 + 38 圆玻璃刷新钮。
- 3 个统计格（全部任务 / 进行中 / 已完成）：ink@4.5% 底 + ink@8.5% 边，r16，数值 20 Bold / 标签 11。
- 下载设置玻璃卡 r22：下载位置（DirectoryPath）、已用空间（TotalBytesText）、下载限速、并发任务（点击切换，保留 OnCycleSpeedLimit / OnCycleConcurrency）。
- 「已完成任务」段头 + 玻璃任务行 r16/h60：38 r11 下载图标座、标题 14 SemiBold、大小 12、「已完成」胶囊、打开文件 / 删除。
- 空态玻璃卡（download 图标 + 说明），保留 OnOpenFile / OnDelete / OnOpenFolder / OnRefresh。

### StatsPage（听歌统计）

依据 `ListeningStatsScreen.kt`：

- 固定头部：44 BackTile（arrow_back，Frame.GoBack）+ `听歌统计` 20 Bold + 近 7 天 / 近 30 天 / 全部时间三枚 Toggle 胶囊（选中 AppAccent 实心，由代码随 State 同步）+ 刷新圆钮。
- 空态玻璃卡（library 图标 + 「还没有听歌记录，放一首歌开始吧」），无数据时隐藏全部卡片。
- 2×2 数字格 r20：总播放次数 / 听过歌曲 / 听歌天数 / 陪伴天数（数值上、标签下）。
- 听歌时长卡（累计 / 日均 / 深夜占比）；听歌趋势卡（按时长切换、柱图、range·metric 脚注）。
- 时段分布卡改为 6 行 ValueRow（label 13 sec / value 14 Medium），去掉旧 ProgressBar；补「🌙 深夜和凌晨共占 N%」评语。
- 连续听歌行；常听歌曲 / 常听歌手榜：名次 + 标题/歌手 + 播放数 + 3px 比例条（`StatsSongRow` 新增 Rank / Ratio，`StatsArtistRow` 新增 Rank）。
- 「最近在听」卡首次上屏（原 VM 已有 RecentSongs 未使用）：行可点 → 新增 `StatsViewModel.PlayRecentAsync`，按最近顺序起播。
- 新增 VM 属性 `IsWeek/IsMonth/IsAll`；`PlayRecentAsync`；`TopSongs` 仍可点播放（保留桌面便利）。

### RemotePage（远程音乐服务）

依据 `RemoteSourcesScreen.kt`：

- 头部 BackTile + `远程音乐服务` 22 Bold + 副标（去掉旧页头「新建连接」按钮，新建移入连接卡右上）。
- 信息条（Message，primary@14% 底 r14）/ 错误条 / 导入进度玻璃卡。
- 左列 460 玻璃卡 r26「已配置的连接」+ 右上「＋ 新建连接」+ 连接行（44 r14 协议徽章显示 ProtocolText、名称 14.5 SemiBold、地址/状态 10.5、行内 测试 / 导入 / 补全元数据 / 编辑 / 删除 胶囊按钮 + 启用切换）；空态玻璃卡（library 图标 + 引导文案）。
- 右列玻璃卡 r26 表单（保留全部字段 ProtocolBox/NameBox/HostBox/PortBox/BasePathBox/UserBox/PasswordBox/HttpsToggle/FormTitle 及所有既有事件），按钮改胶囊风格。
- 新增 `OnBack` → Frame.GoBack。
- 与 Android 差异（数据层不具备）：缓存清理卡、批量补全全部/封面、目录浏览 Sheet、删除确认、启用即导入等仍按 Windows 现有命令工作。

### 验证

- 全量 build（CatClawMusic.Windows.slnx）0 错误；测试 1261/1261 通过。
- 截图：`artifacts/downloads-v2.png`、`artifacts/stats-v3.png`、`artifacts/remote-v2.png`（实际运行：更多 → 下载管理 / 聆听统计 / 远程源）。
- 辅助脚本新增 `artifacts/ui-menu-capture.ps1`（更多菜单导航，偶发需重试）。

### 仍可继续

- NeteasePage（6-tab Hub，数据缺口较大：推荐/榜单/歌手/热搜等 VM 未接）、BatchPage、SongToolsPage、SongDetailPage、AssistantPage、SettingsPage/SettingsSectionPage、BackupPage、DesktopLyricsWindow。
## 页面级 Android 对齐 · 第 6 轮：歌曲详情 + 设置枢纽 / 分组页 + 备份恢复

### SongDetailPage（歌曲详情 · Android 横屏三栏）

依据 `SongDetailScreen.kt` 横屏分支：

- 左栏 262：44 BackTile（ink10% 底 + ink16% 边、r14、arrow_back 22）+ `歌曲详情` 16 Bold + 36 更多；封面 152 r18（外圈 176 r30 primary 20% 光晕），无图首字占位；歌名 17 Georgia SemiBold；歌手 11；来源 / 格式 / 时长三颗透明胶囊（11sp、ink8% 底 + ink16% 边）。
- 中栏 286：歌词卡改 r18 玻璃（ink10%/ink16%），标题 `歌词` 12 SemiBold + 滚动预览 + 行数；保留独立滚动。
- 右栏：歌曲信息卡改 r18 玻璃；标题行 3 个 34×34 r10 编辑按钮（`nav_lyrics` 歌词匹配 / `album` 封面匹配 / `edit` 编辑标签）——**修复此前三个按钮全部落到 `OpenBatch()` 的 bug**，现分别 `OpenTools(Lyrics/Cover/Tags)`。
- 信息格改「标签上 / Monospace 值下」：专辑、艺术家整行，其余 3 列 × 3 行（流派 / 发行年份 / 曲目 / 时长 / 音质 / 文件格式 / 文件大小 / 来源 / 播放次数）+ 添加时间整行；格高 50 / 58，r12，ink6% 底 + ink10% 边；文案对齐 Android（年份→发行年份、音轨→曲目、码率→音质、格式→文件格式、大小→文件大小）。
- 更多菜单精简为 Android 的「播放此曲」「复制文件路径」（编辑入口回到三个 icon 按钮）。

### SettingsPage（设置枢纽）

依据 `SettingsScreen.kt` 横屏双列分支：

- 保留四组 13 入口与全部导航；组卡由 Acrylic 实底改为 Android 玻璃（`#1A4A3A44` 底 + `#294A3A44` 边，r22）。
- 组标题改 Android `SettingsGroupLabel`（12 Medium、字符间距 1.4、secondary 80%、外边距 16,16,0,8）。
- HubRow：图标座 38 r12 primary16% 底 + primary24% 边、图标 20；标题 13.5→15 SemiBold；副标题 11.5→12；chevron 14→16；分隔线左缩进 66、ink7%。
- 页头改为 22 Bold + 13 副标；内容边距 20,8,20,20。
- 平台差异保留：Windows 独有「歌词源插件」；「权限管理」不建空入口。

### SettingsSectionPage（设置分组页，10 个 section）

- 全页 26 张节卡统一换 Android 玻璃：`#1A4A3A44` 底 + `#294A3A44` 边，圆角 12→22；Back 按钮 34 r10 → 44 r14（ink10% 底 + ink16% 边、arrow_back 22）。
- 保留全部 section key、55 个 `On*` 事件、7 个 x:Name、所有命令。
- 修正「外观」节的过时说明：改列现有浅色调色板（#9FB4D9 / #7ED8C3 / #4A3A44、#F7F8FC→#EFF2F9→#E6EAF4）与「已移除深色主题、玻璃 r22–r26」；发现页背景说明更新为 Hero + 快捷块 + 三货架 + 实时 Mica/Acrylic。
- 说明：桌面端保留的 EQ / 音效 / 远程缓存 / 歌词源插件等 Windows 独有能力仍在该页（Android 无对应），属功能保留差异。

### BackupPage（备份与恢复）

依据 `BackupRestoreScreen.kt`：

- 页头：44 BackTile + `备份与恢复` 22 Bold + 13 副标「将应用数据备份到本地，或从备份恢复。」；全宽内容（去掉旧 900 MaxWidth 的左对齐）。
- 三张 r22 玻璃卡（填充 16）：`备份数据`（进度 / Message / Error / 创建备份 filled 胶囊 / 备份目录）、`选择备份内容`（全选 outline 胶囊 + 5 行「标签左 / ToggleSwitch 右」GlassSwitch 行 + 未勾选提示）、`恢复数据`（空态玻璃内卡 library 图标 + `选择备份文件`；文件行 = 文件名 13 Medium + 大小 11 + outline `恢复数据` 胶囊）。
- 数据仍为 Windows 5 项（歌单 / 播放记录 / 收藏 / 艺人资料 / 艺人封面），未伪造 AI/模型/聊天 3 项；提示文案改为「AI 配置 / 聊天记录 / 记忆等备份位只保留文件结构，不写入实际数据」。
- VM 新增 `CanCreate` / `CanSelectAll` / `CanRestore`（随 State 通知），按钮正确置灰；`OnItemToggle` 改处理 ToggleSwitch，全选联动经实测（首项 Off 后状态同步）。
- 保留 Windows 恢复确认框（标题「恢复备份」、默认取消、说明恢复后果）。

### 验证

- 全量 build（CatClawMusic.Windows.slnx）0 错误；测试 1261/1261 通过。
- 截图：`artifacts/songdetail-v2.png`、`artifacts/settings-v2.png`、`artifacts/settings-section-v2.png`、`artifacts/backup-v4.png`；交互实测 `artifacts/backup-toggle-test.png`。
- 运行路径：播放页 → 歌曲菜单 → 查看歌曲信息；侧栏设置 → 外观；设置 → 备份与恢复。

### 仍可继续

- NeteasePage（6-tab Hub，VM 数据缺口最大）、BatchPage、SongToolsPage、AssistantPage（chat/ChatScreen.kt）、DesktopLyricsWindow；SettingsSectionPage 内个别控件（按钮/ToggleSwitch/Slider）仍为默认 WinUI 样式，可继续做 GlassSwitch/Pill 化。
## 页面级 Android 对齐 · 第 7 轮：网易云 Hub（4 tab）+ 歌曲工具 / 批量处理 / AI 助手壳层 + 胶囊模板修复

### NeteasePage（网易云音乐 Hub）重写

依据 `NeteaseMusicScreen.kt` + HubParts；数据层缺口（每日推荐 / 排行榜 / 歌手 / 热搜 / 用户资料）不伪造，按 Windows 现有数据裁剪为 4 个 tab：

- 顶栏：44 BackTile + `网易云音乐` 22 Bold + 音质胶囊（CycleQualityCommand，State.QualityText）+ 账号胶囊（新增 `NeteaseViewModel.AccountPillText`：已登录=昵称、未登录=登录，点击切「我的」tab）。
- HubTabsBar：`推荐 / 搜索 / 歌单 / 我的`（ToggleButton 14sp、选中 Bold + 18×3 下划线 + 主文字色；代码 `SelectTab` 切面板）。
- 状态条（Busy 进度 / Message / Error）；推荐 tab：3 张渐变 Hero 卡（私人漫游→FM、歌单广场→歌单 tab、在线搜索→搜索 tab；150×110 r16）、推荐/我的歌单横滚货架（118 封面 r10 卡 + 名称 + 首数，点击直接打开并切到搜索结果）、私人 FM 玻璃卡（模式 ComboBox、开始漫游、红心 / 下载当前歌曲、当前曲目标题）。
- 搜索 tab：40 高圆角搜索框 + 搜歌曲 / 搜歌单胶囊；歌单链接框 + 打开歌单 / 导入到本地；`在线歌曲` 结果列表 = Android 行（46 r8 封面、14.5 SemiBold 标题、11 歌手、10 专辑、Badge、时长 + play 图标），整行可点播放；空态提示。
- 歌单 tab：State.PlaylistTitle + 数量；54 r10 封面行（名称 14.5、描述 / 首数、导入 + 打开胶囊）；空态。
- 我的 tab：已登录卡（56 圆头像 + 昵称 18 Bold + 退出登录）；未登录卡（手机号 + 密码 / 验证码 / Cookie 全套登录入口保留）；私人 FM 控制卡。
- 交互打通：搜歌单有结果 → 切歌单 tab；打开歌单 / 歌单链接 / 私人 FM 有曲目 → 切搜索 tab；`OnFmModeChanged` 加 `_ready` 守卫避免初始化时自动拉 FM。
- 实测：搜索 "Aimer" → 20 首结果正常渲染（封面 / 标题 / 歌手 / 专辑 / Badge / 时长）。

### SongToolsPage（歌曲工具：歌词匹配 / 封面匹配 / 编辑标签）

- 页面头改 Android 风：44 BackTile（ink10%/16%、r14、arrow_back 22）+ Header 22 Bold + Subtitle 13 secondary。
- 2 张主卡改 r22 玻璃（ink10% 底 + ink16% 边），输入框 / 封面占位 / 内部底色统一 `#144A3A44`；保留全部字段、模式与命令。

### BatchPage（批量处理）

- 标题 22 Bold + 副标 13；3 张主卡改 r22 玻璃（ink10%/16%），内嵌底 `#144A3A44`；保留选歌列表 / 操作选择 / 任务列表全部逻辑与命令。

### AssistantPage（Yuki）

- 头部返回改 44 r14 玻璃 BackTile + arrow_back 22；聊天主体 / 输入条 / 全部命令不动（Windows 端 ChatScreen 与 Android 语义差异大，后续如需再单独调研对齐）。

### 自定义胶囊模板修复（跨页）

- 发现 Netease / Backup / Remote / Stats 的自定义 `ControlTemplate` 里 ContentPresenter 未消费 `Padding`，胶囊按钮宽度被压成"圆点"（如 搜歌曲 / 创建备份 / 全选 / 近 7 天）。
- 已统一在 ContentPresenter 上加 `Margin="{TemplateBinding Padding}"`；备份 / 搜索页重新截图确认胶囊恢复正常宽度（`artifacts/backup-v5.png`、`artifacts/netease-search-v3.png`）；Remote / Stats 的胶囊同步修正（旧截图 `remote-v2.png`、`stats-v3.png` 为修复前，仅按钮宽度略有差异）。

### 验证

- 全量 build（CatClawMusic.Windows.slnx）0 错误；测试 1261/1261 通过。
- 截图：`artifacts/netease-v2.png`（推荐）、`netease-search-v3.png`（搜索）、`netease-search-results-v2.png`（Aimer 搜索结果）、`netease-mine-v2.png`、`netease-playlist-v2.png`、`songtools-v2.png`、`batch-v2.png`、`backup-v5.png`。
- 新增辅助脚本 `artifacts/ui-more-capture.ps1`（按 ControlType.Button 过滤 rail 的「更多」）。

### 仍可继续

- DesktopLyricsWindow（独立置顶歌词窗）、AssistantPage 气泡/输入条进一步 ChatScreen 化；NeteasePage 榜单 / 歌手 / 每日推荐需先补 VM/服务数据；SettingsSectionPage 控件级 GlassSwitch/Pill 化；BatchPage 列表行 / 复选框样式。
## 页面级 Android 对齐 · 第 8 轮：设置分组页控件级对齐 + 全局强调色 + 助手头部复验

### 全局：默认 WinUI 控件改用 Android 强调色

- 在 `App.xaml` 覆盖系统强调色资源：`SystemAccentColor #6D80A8`（及 Light1–3 / Dark1–3 对应 Android 浅底加深链路）。
- 效果：`Slider` 激活轨 / 滑块、`ToggleSwitch` 轨道、`CheckBox`、输入框聚焦下划线、`ComboBox` 焦点等默认 WinUI 控件不再发蓝，统一为 Android 的灰蓝强调色。
- 仅影响默认模板控件；自绘 AppIcon / 胶囊 / 玻璃卡不变。

### SettingsSectionPage（设置分组页）

- 内容容器由 `MaxWidth=760 HorizontalAlignment=Left` 改为全宽（`HorizontalAlignment=Stretch`，去掉 MaxWidth），与 Downloads / Backup / Stats 等页一致，卡片铺满内容区；实测裁掉旧版只占左侧一半的问题。
- 配合全局强调色，`通用设置` 中的 音量 Slider、5 段 EQ、低音增强、ToggleSwitch（音效开关）、ComboBox 全部转为 Android 强调色；Glass 卡 r22 与 ink10%/16% 配方保留。
- 外观 / 桌面歌词 / 本地音乐 / 网络同步 / Yuki 与 AI / 插件 / 歌词规则 / 诊断 / 关于等 section 结构与事件未动（55 个 On*、7 个 x:Name 保留）。
- 截图：`artifacts/settings-general-v3.png`（`settings-general-v1.png` 为对齐前对照：右侧空白 + 蓝色控件）。

### AssistantPage（Yuki）

- 上一轮头部改动复验：44 r14 玻璃 BackTile + arrow_back 22 + Yuki 20 Bold / 12 副标 + 34 圆头像，消息气泡与输入条布局未受影响。
- 截图：`artifacts/assistant-v2.png`。

### 验证

- 全量 build（CatClawMusic.Windows.slnx）0 错误；测试 1261/1261 通过。
- 截图：`artifacts/settings-general-v3.png`、`artifacts/assistant-v2.png`（另 `settings-general-v1.png` 为对照）。

### 下一轮建议（收尾审计）

- 逐一核对主要路由（发现→播放→歌单→音乐库→队列→全屏歌词→下载→统计→远程→歌曲详情→设置→备份→网易云→工具→批量→助手）无旧样式残留；核对暗色主题已完全移除、图标不再有 SymbolIcon/FontIcon（标题栏除外）。
- DesktopLyricsWindow 保持 Windows 独立悬浮窗形态（Android 为悬浮球/歌词 overlay，非同一形态）；可选最后一次轻量配色统一。
- 数据缺口项（网易云榜单/歌手/每日推荐、远程缓存卡、备份 8 项）保持如实降级，不伪造。
## 页面级 Android 对齐 · 第 9 轮：收尾审计与残留修复

### 静态审计（全 Views）

- `FontIcon` / `SymbolIcon`：仅剩窗口标题栏的 3 个 caption 按钮（最小化 / 最大化 / 关闭，ShellWindow）。其余全部为 Android `AppIcon`。
- `AppSurfaceSolidBrush`（旧 Acrylic 卡）：Views 中已清零；`AppSurfaceSunkenBrush` 仅作为 ink 4% 输入/占位底，符合浅色玻璃语言。
- `AppPageTitleStyle` / 旧主色 `#8FA3CC`：Views 中已无残留。
- 深色硬编码仅剩两处有意保留：`FullLyricsPage`（Android 全屏歌词为深色页）与 NowPlaying 分享海报预览（海报底色）；`DesktopLyricsWindow` 为独立悬浮歌词窗（Android 对应悬浮球/歌词 overlay，形态不同）。

### 修复的暗色主题残留

- **LibraryHubPage**：此前仍用 `#0BFFFFFF / #16FFFFFF / #0DFFFFFF / #1FFFFFFF` 等白色 alpha（深色主题遗留，放在浅底几乎不可见）→ 改为 ink 对应 alpha（`#0B4A3A44 / #164A3A44 / #0D4A3A44 / #1F4A3A44`）；图标座 `#0F8FA3CC/#128FA3CC` → `#299FB4D9`（20% 主色）+ `#3D9FB4D9` 边；音质分布卡由旧 Acrylic 改 r18 玻璃（ink10%/16%）。对齐后截图 `artifacts/library-hub-v3.png`：4 个统计格、4 个入口格、音质分布、资料库 4 项、工具 5 项清晰可见。
- **SettingsSectionPage**：桌面歌词等处的白色分隔线 `#1AFFFFFF/#12FFFFFF`、进度条白底 `#1FFFFFFF` 改为 ink 对应（`#1A4A3A44/#124A3A44/#1F4A3A44`）；`artifacts/settings-desktop-lyric-v2.png` 确认玻璃卡 + 强调色 Slider/Toggle/单选框显示正常。

### 路由冒烟（UIA 实测）

- 设置枢纽 11 个入口逐一点击 + 返回：外观 / 桌面歌词 / 本地音乐 / 网络同步 / 歌词源插件 / 歌词规则 / Yuki 与 AI / 通用设置 → SettingsSectionPage；备份与恢复 → BackupPage；诊断日志 / 关于 → SettingsSectionPage；11/11 成功，无 `last-crash.log`。
- 主要路由（前几轮已截图）：发现 → 正在播放（全屏，侧栏隐藏；「收起回音乐库」返回）→ 歌单 → 音乐库枢纽 → 队列 → 全屏歌词 → 下载 → 统计 → 远程 → 歌曲详情 → 设置 → 备份 → 网易云（4 tab / 搜索实测）→ 歌曲工具 → 批量 → 助手。
- 全局强调色覆盖后回归：Discover（`discover-final.png`）、NowPlaying（`nowplaying-final.png`）、LibraryHub、Settings 各页视觉正常。

### 结论

- 主要页面（发现、正在播放、歌单 / 详情、音乐库 / 详情 / 枢纽、队列、全屏歌词、下载、统计、远程、歌曲详情、设置枢纽 / 分组、备份、网易云 Hub、歌曲工具、批量、助手）已按 Android 的图标、浅色调色板、玻璃配方（ink10%/16%、r22–r26）与布局语言完成重写并经截图验证；全量 build 0 错误、1261/1261 测试通过。
- 保留的已知差异（如实降级，未伪造）：网易云榜单 / 歌手 / 每日推荐等需补 VM/服务数据；远程缓存卡 / 批量补全 / 目录浏览、备份 8 项 vs 5 项受数据层限制；DesktopLyricsWindow 为 Windows 独立窗；Android 运行时权限管理无 Windows 对应入口。