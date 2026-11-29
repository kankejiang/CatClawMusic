# CatClawMusic Windows · M0 + M1 验收记录

日期：2026-11-28
环境：Windows 11 · .NET 11 SDK · WinUI 3（Windows App SDK 2.6.5）· NAudio 3 · 扬声器 `Realtek(R) Audio`
测试曲库：`D:\Code\CatClawMusic\.workbuddy\test-music`（3 首：MP3 / FLAC / 30 秒 WAV，带 `.lrc` 侧车）

## 1. 自动验收

```powershell
dotnet build CatClawMusic.Windows.slnx -c Debug
dotnet test CatClawMusic.Tests -c Debug --no-build
pwsh tools/mvvm-check.ps1
```

结果：

| 项目 | 结果 |
| --- | --- |
| 完整 solution 构建 | 成功，0 警告 0 错误；`MvvmGate` 在 BeforeBuild 通过 |
| xUnit | 48 / 48 通过（Core 规则、Data schema/仓储/扫描、Architecture 5 项 + DI 注册） |
| MVVM 闸门单独执行 | `MVVM gate passed` |
| Schema 对照 | 17 张表逐列匹配 `catclaw.reference.sqlite.sql` |

## 2. 手工验收

| 步骤 | 观察结果 |
| --- | --- |
| 启动应用 | 音乐库页正常；99px 玻璃侧栏 + 底部播放条；无崩溃日志 |
| 设置 → 重新扫描 | `扫描完成：3 首，新增 3`；本地歌曲计数更新为 3 |
| 重启应用 | 扫描目录与 3 首曲目仍在（JSON 设置 + SQLite 持久化） |
| 音乐库列表 | 3 行：219 秒 MP3、4 秒 FLAC、30 秒 WAV；标签/时长正确 |
| 点播 30 秒 WAV | 自动进入正在播放；`00:06 / 00:30` 实时推进；诊断 `MediaFoundation Pcm 44.1kHz 2ch → 混音 48kHz`、输出 Realtek、低延迟开 |
| 歌词 | `.lrc` 7 行窗口显示，当前行随播放位置切换 |
| 暂停 / 继续 | 暂停后时间冻结，继续后从原位置推进 |
| 播放队列 | 3 行、当前曲标记、点播切换、底栏与队列同步 |
| 自动下一首 | 4 秒 FLAC 播完后自动切到下一首；替换管线不再误触发跳曲 |

截图（`D:\Code\CatClawMusic\.workbuddy\screenshots\`）：

- `winui-m1-final-nowplaying-crop.png` — 正在播放 + 歌词 + 传输控制
- `winui-m1-final-queue-crop.png` — 队列与当前曲标记
- `winui-m1-scan-done.png` — 扫描完成 2 首（修复前截图；最终扫描为 3 首）
- `winui-m1-settings-clean.png` — 设置页（目录/计数已显示）

## 3. 本轮实测修复

1. **换曲竞态**：旧 `WasapiPlayer.Stop()` 触发的 `PlaybackStopped` 被当成曲终，自动跳到下一首，导致点长曲又落回短曲。修复为「只接受当前管线的停止事件 + 替换管线时抑制旧事件」，复验 30 秒曲目进度正常推进。
2. **设置页空提示**：已添加目录后仍显示「还没有添加目录」。原因是 `x:Bind ... Folders.Count` 的嵌套计数未刷新；改为 `SettingsUiState.HasFolders` + `BoolToVisibility`。
3. **测试期望/实现对齐**：同脚本同刻 LRC 行不再被吞并；逐字填充期望改为按字符进度；扫描器空 `LyricsPath` 参数用 `DBNull` 绑定；schema 对照解析支持一行两列；Page↔VM 命名闸门接受去 `Page` 后缀的约定。
4. **M0 闸门落地**：`tools/mvvm-check.ps1`、WinUI csproj `MvvmGate`、架构测试（Page/VM 一对一、DI 注册、VM 构造仅接口、VM 无 `.Result`/`.Wait`/`[ObservableProperty]`）。

## 4. 已知未做自动化

- 进度条拖动：`NowPlayingPage.OnSeekReleased → SeekTo` 已接线；UIA 只改 Slider 的 RangeValue 不会触发 `PointerReleased`，本轮未作为通过项。
- 上一首 / 下一首按钮：`PlayQueue.Next/Previous` 已有单测；GUI 按钮本轮受桌面其他窗口占用影响，仅验证了自动下一首与队列点播。
- M1 的提示文案仍在 VM 内（纯字符串，不依赖 UI 类型）；M2 抽为状态枚举 + View 资源映射。
