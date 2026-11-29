# CatClawMusic Windows · M3 远程音源与在线音乐验收（完成）

> 日期：2026-11-29
> 范围：M3「在线与远程」全部收尾项：WebDAV、Navidrome/OpenSubsonic、Windows SMB、远程缓存管理、WebDAV/SMB 元数据补全、网易云在线音乐。
> 结论：M3 已完成；M3 时自动化测试 115/115 通过；M4 后全量 133/133 通过，构建 0 警告 0 错误，MVVM 闸门通过。

## 1. 结论

M3 已落地并通过代码、单测与实机验收：

- `dotnet build CatClawMusic.Windows.slnx -c Debug`：**0 警告，0 错误**。
- `dotnet test CatClawMusic.Tests -c Debug`：**133/133 通过**（M3 新增 9 后为 115）。
- `pwsh tools/mvvm-check.ps1`：`MVVM gate passed: Views → ViewModels → Core.Abstractions, Data implements Core.`。
- 三类远程连接均可保存、测试、导入：WebDAV / Navidrome / SMB。
- SMB 使用 Windows 原生 `mpr.dll` 建立共享会话；在 `\\localhost\D$` 管理共享上完成了真实连接、导入与播放。
- Navidrome 歌词三种返回形态都已解析；`structuredLyrics.line[]` 在导入时写成带毫秒时间轴的 LRC，并在正在播放页显示。
- 远程缓存支持查看音频/封面/歌词占用；缓存服务可按音频、歌词、封面分类清理，设置页提供「清理音频缓存」与「清理全部远程缓存」两个入口。
- WebDAV/SMB 缺时长曲目可按连接手动补全 Duration/Artist/Album；WebDAV 2 首从 `00:00` 补成 `00:04` 与 `00:30`，SMB 4 首全部补齐。
- 网易云在线音乐已接入网页接口：匿名推荐歌单、搜索歌曲/歌单、私人 FM、歌单详情、播放取链、歌词；实测搜索「周杰伦」返回 20 首，播放《屋顶》到 `00:07 / 05:19` 并显示在线歌词。

## 2. 分层与新增文件

| 层 | 文件 | 作用 |
| --- | --- | --- |
| Core | `Core/Models/LibraryModels.cs` | `ConnectionProfile`；SMB 复用 host/port/BasePath/凭证字段 |
| Core | `Core/Remote/RemoteSourceRules.cs` | 默认端口、音频/歌词/图片扩展名、远端标题、父目录、侧车键 |
| Core | `Core/Remote/SmbPath.cs` | SMB 共享/路径拆分、UNC 根与绝对路径、RemoteId、显示串 |
| Core | `Core/Abstractions/RemoteSourceAbstractions.cs` | `IRemoteSourceService`、`IRemoteTrackCache`、`IRemoteArtworkCache`、`IRemoteLyricsCache`、`IRemoteCacheService`、`RemoteBackfillResult`、缓存统计模型 |
| Core | `Core/Abstractions/NeteaseAbstractions.cs` | `OnlineTrack`、`OnlinePlaylist`、`OnlineAccount`、`OnlineLyrics`、`INeteaseService` |
| Data | `Data/Remote/WebDavClient.cs` | PROPFIND、301/302/307/308 重放、`Depth: infinity` 被拒后逐层 BFS、localName XML 解析 |
| Data | `Data/Remote/SubsonicClient.cs` | salt/token 认证、ping/专辑列表/专辑详情/stream/getCoverArt、`getLyricsBySongId` |
| Data | `Data/Smb/SmbNativeClient.cs` | `WNetAddConnection2/WNetCancelConnection2`、递归枚举、UNC 流地址、错误码映射 |
| Data | `Data/Remote/RemoteSourceService.cs` | 三类源测试/导入、SMB 导入、Navidrome 并排歌词、元数据补全 |
| Data | `Data/Remote/RemoteTrackCache.cs` | HTTP 下载、SMB UNC 复制到本地、缓存键 `Protocol\|RemoteId` |
| Data | `Data/Remote/RemoteArtworkCache.cs` | 远程封面落本地 `covers/remote` |
| Data | `Data/Remote/RemoteLyricsCache.cs` | WebDAV 侧车与 Navidrome 内联歌词落本地 `remote-cache/lyrics` |
| Data | `Data/Remote/RemoteCacheService.cs` | 统计/清理音频、封面、歌词三类缓存 |
| Data | `Data/Netease/NeteaseWeapi.cs` | AES-128-CBC 双层 + RSA NoPadding，`/api` 转 `/weapi` |
| Data | `Data/Netease/NeteaseSessionStore.cs` | 登录态写 `%CATCLAW_HOME%/netease-session.json` |
| Data | `Data/Netease/NeteaseApiClient.cs` | 搜索、推荐/我的歌单、歌单详情、FM、歌词、播放取链 |
| Data | `Data/Netease/NeteaseService.cs` | 登录/恢复/登出、在线检索、播放解析、歌词缓存 |
| Data | `Data/Audio/WasapiPlaybackService.cs` | 远程曲先走缓存/复制再解码 |
| WinUI | `WinUI/ViewModels/RemoteViewModel.cs` | 连接表单、SMB 校验、测试、导入、补全进度；只调 Core 接口 |
| WinUI | `WinUI/ViewModels/SettingsViewModel.cs` | 远程缓存统计、清理命令、在线音乐入口 |
| WinUI | `WinUI/ViewModels/NeteaseViewModel.cs` | 在线音乐状态、登录、搜索、歌单、FM、播放 |
| WinUI | `WinUI/Views/NeteasePage.xaml(.cs)` | 在线音乐页：登录卡、搜索、歌单列表、歌曲列表、播放 |
| WinUI | `WinUI/CompositionRoot.cs` | 全部远程/缓存/网易云接口 → Data 实现的唯一装配点 |

依赖方向保持：View → ViewModel → Core.Abstractions；HTTP、SQLite、NAudio、mpr.dll 只在 Data。

## 3. 自动化测试

在 M3 第一批 106 项基础上新增 9 项；M4 再新增 18 项，当前总数 **133**：

| 测试类 | 覆盖 |
| --- | --- |
| `RemoteSourceRulesTests` / `RemoteSourceTests` | 连接 CRUD、WebDAV XML、Subsonic token/URL、封面/歌词缓存鉴权、远程 id 去重 |
| `RemoteExtensionTests` | `SmbPath` 拆分/UNC/显式共享名；Subsonic 三种歌词返回形态 |
| `RemoteCacheServiceTests` | 缓存统计分类、只清音频保留歌词/封面、全部清理 |
| `NeteaseParsingTests` | 网易云歌曲/歌单字段、歌词+翻译、MD5 |

验收命令：

```powershell
dotnet build CatClawMusic.Windows.slnx -c Debug
dotnet test CatClawMusic.Tests -c Debug
pwsh tools/mvvm-check.ps1
```

## 4. 实机验收（隔离数据目录）

```powershell
$env:CATCLAW_HOME = 'D:\Code\CatClawMusic\.workbuddy\m3-home'
```

### 4.1 WebDAV 与 Navidrome

- 本地模拟服务 `fake-webdav-server.py`（18099，Basic `demo:secret`）导入 2 首；`fake-subsonic-server.py`（18098）导入 1 首。
- 曲库显示 `曲库 3 首 · 本地 0 首`；WebDAV Tone 首次缓存 5,292,044 bytes，播放 `00:12 / 00:30`。
- Navidrome 重复导入 `新增 0，更新 1`，证明按 `Source+Protocol+RemoteId` 去重。
- 远程封面在曲库与正在播放页均显示；WebDAV 侧车 `.lrc` 与 Navidrome 歌词都落到 `%CATCLAW_HOME%\remote-cache\lyrics`。

### 4.2 SMB（Windows 共享）

本机没有独立 SMB 服务，验收使用 Windows 自带管理共享：

- 协议 `SMB（Windows 共享）`、host `localhost`、port `445`、BasePath `/D$/Code/CatClawMusic/.workbuddy/test-music`、用户名/密码留空（走当前会话）。
- 「测试当前表单」显示 `连接成功：\\localhost\D$ 已连接`。
- 首次导入 `新增 3 首，更新 0 首`；加入 `SMB Unique.mp3` 后再导入 `新增 1 首，更新 3 首`。
- 点击 `SMB Unique` 播放：正在播放页 `00:02 / 00:05`，诊断 `Pcm 44.1kHz 1ch → 混音 48kHz Extensible`，无 `MediaFoundationException`。
- 修复点：MediaFoundation 直接打开 UNC 会报 `0x80070003`；`RemoteTrackCache` 已把 SMB UNC 先复制到 `remote-cache`，再交给解码器。
- 对 `Live SMB` 点「补全时长/歌手」：`补全完成：更新 4 首，跳过 0 首，失败 0 首`。

### 4.3 Navidrome 歌词

- 模拟服务新增 `getLyricsBySongId.view`，返回 `lyricsList.structuredLyrics.line[]`（0/1000/2000/3000 毫秒，4 行）。
- 重新导入 `Fake Navidrome`：`新增 0 首，更新 1 首`；本地 LRC 内容为：
  `[00:00.000]Navidrome 歌词第一行` 至 `[00:03.000]Navidrome 歌词第四行`。
- 播放 `Remote Sample`：正在播放页标题 `Remote Sample`，歌词窗口显示上述 4 行。

### 4.4 远程缓存查看/清理

- 初始统计：`远程缓存 17.3 MB · 13 个文件`，明细 `音频 17.3 MB · 封面 36.6 KB · 歌词 2.6 KB`。
- 点「清理音频缓存」：`远程缓存 39.2 KB · 9 个文件`，`音频 0 B · 封面 36.6 KB · 歌词 2.6 KB`；封面和歌词保留。
- 点「清理全部远程缓存」：`远程缓存 0 B · 0 个文件`，三项均为 `0 B`。

### 4.5 WebDAV/SMB 元数据补全

- 导入后 WebDAV 两首 `DurationSeconds = 0`，曲库显示 `00:00`。
- 对 `Fake WebDAV` 点「补全时长/歌手」：`补全完成：更新 2 首 2/2`；曲库变为 `00:04`（Sample）与 `00:30`（Tone）。
- 补全在事务内更新 Duration/Artist/Album、补 SongArtists、刷新 Album SongCount；无标签的曲目跳过，不写入空值。
- 注意：补全会把完整音频下载/复制到缓存，属于用户手动触发，不在自动导入步骤里。

### 4.6 网易云在线音乐

- 未登录时自动加载推荐歌单，证明匿名 API 可用。
- 搜索「周杰伦」：状态 `找到 20 首`，右侧标题 `搜索歌曲：周杰伦`，列表显示封面/歌手/专辑/时长/VIP 标记。
- 打开推荐歌单《我对你何止半分真心》：状态 `222 首`，右栏标题切到歌单名，加载曲目列表。
- 播放《屋顶》：进入正在播放页 `00:07 / 05:19`，显示在线歌词（作词/作曲/编曲与正文），解码 `Pcm 44.1kHz 2ch → 混音 48kHz Extensible`。
- 登录 UI 提供 Cookie / 手机号密码 / 短信验证码三种方式；本轮匿名路径已验证，真实账号需用户凭据后复验。
- 在线播放已切到 Android 同款 eapi 通道：`/eapi/song/enhance/player/url/v1` 按音质档位取链，音质可循环切换；红心、听歌打卡、登录 token 续期也已接入。会员/版权曲仍受网易云服务端限制。

## 5. 截图索引

| 文件 | 内容 |
| --- | --- |
| `m3-remote-test.png` / `m3-subsonic-test.png` | WebDAV / Navidrome 测试成功 |
| `m3-library-three.png` | 3 首远程曲库（2 WebDAV + 1 Navidrome） |
| `m3-remote-playing.png` | WebDAV 远程 Tone 播放 00:12/00:30 |
| `m3-nav-lyrics-import.png` | Navidrome 重新导入，`新增 0，更新 1` |
| `m3-nav-lyrics-play2.png` | Remote Sample 播放页显示 Navidrome 4 行歌词 |
| `m3-smb-form.png` / `m3-smb-test.png` | SMB 表单与 `\\localhost\D$ 已连接` |
| `m3-smb-imported.png` / `m3-smb-imported2.png` | SMB 导入 3 首 / 再次导入新增 1 更新 3 |
| `m3-smb-playing4.png` | SMB Unique 播放 00:02/00:05 |
| `m3-smb-backfill.png` | SMB 补全 `更新 4 首，跳过 0 首，失败 0 首` |
| `m3-backfill.png` / `m3-library-after-backfill.png` | WebDAV 补全 2 首与补全后时长 |
| `m3-cache-settings-bottom.png` | 远程缓存 17.3 MB / 13 文件 |
| `m3-cache-cleared-audio.png` | 只清音频后 39.2 KB / 9 文件 |
| `m3-cache-cleared-all.png` | 全部清理后 0 B / 0 文件 |
| `m3-online-page.png` | 在线音乐页未登录与推荐歌单 |
| `m3-online-search.png` | 搜索「周杰伦」20 首 |
| `m3-online-playlist.png` | 打开 222 首歌单 |
| `m3-online-playing2.png` | 在线播放《屋顶》00:07/05:19 与歌词 |

## 6. 已知差异与下一步

- **M4 已完成**：MonetPalette/FrostedFlow/CoverFlow 算法、桌面歌词置顶窗口、AI 助手（OpenAI-compatible）、插件 v2 清单/协议/目录扫描、诊断包与发布脚本均已落地；详见 `WinUI-M4-Desktop-Verification.md`。
- **网易云 eapi 已完成**：`NeteaseEapi.cs` 实现 AES-128-ECB + MD5 盐 + 设备指纹 + cookie 身份字段 + Set-Cookie 续期；音质档位（标准/极高/无损/Hi-Res/高清臻音）、红心、听歌打卡、token 续期均已接到服务与在线页。
- **网易云真实登录需用户账号**：匿名检索/播放/歌词已验证；Cookie/密码/短信登录代码与持久化已就绪，真实账号需要在用户授权后复验。
- **SMB 只验证了当前会话凭据**：`\\localhost\D$` 不需要显式用户名/密码；带域名账号、密码错误、NAS 共享仍未实机覆盖。`SmbNativeClient.Mapped` 缓存只按 UNC root，换密码后同进程需重启。
- **元数据补全成本高**：会下载/复制整首音频；库大时耗时，后续可改为 Range 取头部。
- **远程音频仍完整落缓存**：没有断点续传/边下边播；SMB 现在也会复制完整文件。
- 远程 URL 可能把 WebDAV Basic 凭据放在 `Songs.FilePath`；UI 已提示不要分享带密码链接，后续可改为按连接 id 取凭据。
- 未执行 `git commit/push`。

## 7. 复现方式

```powershell
# 终端 1：WebDAV
python D:\Code\CatClawMusic\.workbuddy\fake-webdav-server.py --port 18099

# 终端 2：Subsonic
python D:\Code\CatClawMusic\.workbuddy\fake-subsonic-server.py --port 18098

# 终端 3：隔离数据目录启动
$env:CATCLAW_HOME = 'D:\Code\CatClawMusic\.workbuddy\m3-home'
D:\Code\CatClawMusic\CatClawMusic.WinUI\bin\Debug\net11.0-windows10.0.19041.0\win-x64\CatClawMusic.WinUI.exe
```

- WebDAV：协议 `WebDAV`、host `127.0.0.1`、port `18099`、base `/music`、用户 `demo`、密码 `secret`。
- Navidrome：协议 `Navidrome / Subsonic`、host `127.0.0.1`、port `18098`、base `/`、用户 `demo`、密码 `secret`。
- SMB：协议 `SMB（Windows 共享）`、host `localhost`、port `445`、base `/D$/Code/CatClawMusic/.workbuddy/test-music`，凭证留空。

模拟服务仅用于本机验收，是测试工具，不是生产服务。
