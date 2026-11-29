# CatClaw Music Windows M4 验收记录

> 日期：2026-11-29  
> 范围：M4 特效与智能化收尾 + M3 遗留的网易云 eapi/音质/红心/打卡/续期  
> 结论：已完成；`dotnet build` 0 警告 0 错误，`dotnet test` **133/133** 通过，MVVM 闸门通过；自包含发布包已生成。

## 1. 本轮交付

| 领域 | 文件 | 内容 |
| --- | --- | --- |
| 主题算法 | `Core/Theme/MonetPalette.cs` | 封面/壁纸主色相提取，HSL 饱和度夹 `[0.15,0.60]`，深/浅背景 stops 与 glow；对齐 Android `MonetPalette.kt` |
| 主题算法 | `Core/Theme/FrostedFlow.cs` | 4 光点 Perlin 扰动、颜色阶段插值、`TIME_SCALE=0.45` 计时、低分辨率帧渲染；对齐 `FrostedFlow.kt` |
| 主题算法 | `Core/Theme/CoverFlow.cs` | 源图长边 256 缩放、1.6× 过饱和、三层旋转平铺、洗色、盒式模糊 8–25、中心裁剪；对齐 `CoverFlow.kt` |
| 桌面歌词 | `Views/DesktopLyricsWindow.xaml(.cs)` + `ViewModels/DesktopLyricsWindowViewModel.cs` + `Services/DesktopLyricsService.cs` | 置顶/可拖动/无边框窗口；当前行 + 下一行；播放/上一首/下一首直接控制播放器；设置可开关并跨重启恢复 |
| AI 助手 | `Core/AI/AiModels.cs` + `Data/AI/OpenAiCompatibleClient.cs` + `Views/AssistantPage.xaml(.cs)` + `ViewModels/AssistantViewModel.cs` | OpenAI-compatible `/chat/completions`；接口地址/模型/Key 只存本机；消息列表、清空、回车发送、曲库上下文 prompt |
| 插件 | `Core/Plugins/PluginManifest.cs` + `PluginProtocol.cs` + `Data/Plugins/PluginRegistry.cs` | 协议 v2 清单解析/校验/版本比较；换行 JSON-RPC 编解码；`plugins/<id>/plugin.json` 目录扫描；设置页显示可用/坏清单 |
| 诊断 | `Core/Diagnostics/DiagnosticModels.cs` + `Data/Diagnostics/DiagnosticService.cs` | 滚动日志、4MB 轮转、Key/Cookie/Authorization 脱敏；导出只含日志 + 系统摘要的 zip |
| 下载 | `Core/Abstractions/DownloadAbstractions.cs` + `Data/Download/DownloadService.cs` + 在线页按钮 | 在线歌曲取链后下载到 `%CATCLAW_HOME%/downloads`，先写 `.part` 再原子改名 |
| 发布 | `tools/publish-winui.ps1` + `installer/CatClawMusic.iss` | 自包含 win-x64 发布、zip；检测到 Inno Setup 6 时生成安装包 |

## 2. 网易云 eapi 与深度能力

新增 `Data/Netease/NeteaseEapi.cs`，按 Android `NeteaseEapi.kt` 逐项对齐：

- `AES-128-ECB/PKCS5`，Key `e82ckenh8dichen8`；
- 签名原文 `"nobody" + encryptPath + "use" + paramsText + "md5forencrypt"`，MD5 小写；
- 包体 `encryptPath + "-36cd479b6b5-" + paramsText + "-36cd479b6b5-" + digest`，输出大写 hex；
- `/eapi/` 在签名时替换成 `/api/`；
- 请求 `https://interface.music.163.com$path`，form 仅 `params`；
- 响应同时尝试裸密文和 base64 解密；
- 设备指纹持久化到 `%CATCLAW_HOME%/netease-device.json`，cookie 自动补 `os/deviceId/osver/clientSign/channel/mode/appver/NMTID`；
- `/eapi/login/token/refresh` 的 `Set-Cookie` 合并回会话文件。

接线：

- `ResolveStreamAsync` 先走 `/eapi/song/enhance/player/url/v1`，按音质档位降档；登录态失效时先续期再重试，最后才回退网页取链；结果缓存 15 分钟。
- 音质五档：标准 128k / 极高 320k / 无损 / Hi-Res / 高清臻音；未登录自动压到极高。在线页按钮可循环切换并显示当前档位。
- 红心：`/api/playlist/manipulate/tracks`，在线页「红心当前歌曲」。
- 听歌打卡：`/api/feedback/weblog`，播放达到 30 秒或 80% 时长自动上报一次。
- FM：红心与垃圾桶接口已接。
- 会话续期：在线页首次取链失败会尝试续期并重试；成功合并 cookie 写回 `netease-session.json`。

## 3. 验证

命令：

```powershell
dotnet build CatClawMusic.Windows.slnx -c Debug
dotnet test CatClawMusic.Tests -c Debug
pwsh tools/mvvm-check.ps1
pwsh tools/publish-winui.ps1 -SkipInstaller
```

结果：

- build：**0 警告 0 错误**；
- test：**133/133 通过**（新增 `ThemeProcessorTests`、`PluginAndDiagnosticTests`、`SongDetailFormatTests`、`OnlineQualityTests` 等）；
- MVVM：`Views → ViewModels → Core.Abstractions`，Data 实现 Core，闸门通过；
- 发布：`artifacts/win-x64/CatClawMusic.WinUI.exe`，`artifacts/CatClawMusic-win-x64.zip`（约 98 MB，自包含）。

实机截图：

- `screenshots/m4-settings-bottom.png`：设置页桌面歌词/插件/AI/诊断卡片；
- `screenshots/m4-plugins-shell.png`：插件目录扫描到 `Demo Source`，显示「发现 1 个清单，1 个可用」；
- `screenshots/m4-ai-page.png`：AI 助手页与接口配置；
- `screenshots/m4-desktop-lyrics3.png`：桌面歌词窗口显示《CatClaw Test - Tone》当前行「下一首与上一首可用」和下一行「队列同步验证」；
- `screenshots/m4-live-playing.png`：WebDAV 曲目 `00:06 / 00:30` 播放，证明远程链路仍正常；
- `screenshots/m4-desktop-lyrics.png`：首次打开的窗口形态（歌词加载态）。

诊断包实机导出：`m3-home/diagnostics/catclaw-diagnostics-20261129-024722.zip`（309 B，含日志与系统摘要）。

## 4. 边界与说明

- AI 助手本轮验证的是 UI、配置持久化、请求客户端与错误路径；真实模型回复需要用户自己的接口地址和 Key。没有 Key 时页面会明确提示「本地模型可留空；云端接口需要填写」。
- 网易云真实账号登录需要用户凭据；匿名搜索/歌单/播放/歌词路径已实机验证，eapi 请求与回退链路已落地。会员/版权曲仍受服务端限制。
- 主题三套 CPU 算法已移植并有单元测试；Windows 主界面沿用现有深色玻璃视觉，算法输出可供 EffectsLab/后续皮肤直接使用，不改变现有导航结构。
- 插件本轮完成清单、协议、目录发现和管理页计数；插件进程的实际拉起由后续插件安装器接入，协议层已按 Android v2 固定。
- 安装包脚本依赖 Inno Setup 6；未安装时仍输出可运行的 zip 自包含包。

## 5. 封面闪烁修复（2026-11-29）

现象：播放时「正在播放」页大封面持续轻微闪烁，底部迷你播放器也有同样观感。

根因：`NowPlayingUiState` 每 33ms 随播放快照重建，`State.CoverPath` 的 `x:Bind` 每次都会调用 `PathToImageSourceConverter`；旧实现每次都 `new BitmapImage()`，同一路径的封面被反复解码，Image 在解码/清空之间切换。

修复：`PathToImageSourceConverter` 改为按 `path + mtime + length` 缓存同一个 `BitmapImage`（128 项 LRU）。依赖属性收到同一个引用时不会触发重绘，播放页、全屏歌词和底部迷你播放器共用这个 converter。

验证：播放《CatClaw Test - Tone》（00:05 / 00:30）时连续抓取 20 帧，封面区域平均亮度始终为 `131.22`，无单帧闪白；build 0 警告 0 错误，测试 133/133。

