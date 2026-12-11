using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Audio;
using CatClawMusic.Core.Equalizer;
using CatClawMusic.Core.AI;
using CatClawMusic.Core.Lyrics;
using CatClawMusic.Core.Network;
using CatClawMusic.Core.Playback;

namespace CatClawMusic.Core.Settings;

/// <summary>
/// 强类型设置模型，JSON 落盘。字段先从 Android 端真正需要的子集开始，
/// 后续里程碑只增不改语义。
/// </summary>
public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = 1;
    public IReadOnlyList<string> ScanFolders { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 发现页搜索历史（最近在前，最多 10 条；对齐 Android SearchViewModel.history）。
    /// 读盘时用 <see cref="SearchHistoryRules.Sanitize"/> 清洗，写盘前用 Add 维护顺序。
    /// </summary>
    public IReadOnlyList<string> SearchHistory { get; init; } = Array.Empty<string>();
    public float Volume { get; init; } = 0.8f;
    public PlayMode PlayMode { get; init; } = PlayMode.ListRepeat;
    public string Theme { get; init; } = "Dark";
    public string AppLanguage { get; init; } = "";
    public bool EqualizerEnabled { get; init; }
    public string EqualizerPreset { get; init; } = "flat";
    public IReadOnlyList<double> EqualizerGains { get; init; } = new double[5];

    /// <summary>
    /// 低音增强强度 0..100（0 = 关）。受 <see cref="EqualizerEnabled"/> 总开关约束，
    /// 对齐 Android <c>AudioFxSettings.bassBoost</c>。默认 0：升级后听感不变。
    /// </summary>
    public int BassBoost { get; init; }

    /// <summary>
    /// 响度补偿强度 0..100（100 → +10dB，0 = 关）。同样受 <see cref="EqualizerEnabled"/> 约束，
    /// 对齐 Android <c>AudioFxSettings.loudness</c>。默认 0。
    /// </summary>
    public int Loudness { get; init; }

    /// <summary>
    /// 虚拟环绕开关（Haas/中侧近似，独立于均衡器总开关）。
    /// 对齐 Android <c>AudioFxSettings.spatial</c>。默认关。
    /// </summary>
    public bool SpatialEnabled { get; init; }

    /// <summary>
    /// 淡入淡出开关：尾段淡出 + 新曲淡入，两首歌不重叠（对齐 Android <c>crossfade</c>）。默认关。
    /// </summary>
    public bool CrossfadeEnabled { get; init; }

    /// <summary>
    /// 淡入淡出窗口秒数 0..12（默认 4，0 等于关掉）。录制值是区间端点，应用时再夹一次。
    /// </summary>
    public int CrossfadeSeconds { get; init; } = PlaybackFadeRules.DefaultWindowSeconds;
    public bool DesktopLyricsEnabled { get; init; }
    public bool DesktopLyricsTopmost { get; init; } = true;

    /// <summary>
    /// 桌面歌词字号。旧版默认 30；<c>DesktopLyricSettings</c> 的合法范围是 14..32，
    /// 读取时统一经 <c>DesktopLyricSettings.Normalize()</c> 钳位：30 是合法值保持 30，
    /// 越界值拉回边界（如 40→32、10→14）；新装默认沿用 30，保证升级前后观感一致
    /// （Core 的 20 默认只在构造全新 <c>DesktopLyricSettings</c> 时使用）。
    /// </summary>
    public double DesktopLyricsFontSize { get; init; } = 30;

    /// <summary>桌面歌词窗口整体不透明度（旧字段，语义与新增的黑底透明度不同，保留不动）。</summary>
    public double DesktopLyricsOpacity { get; init; } = 0.92;

    /// <summary>
    /// 桌面歌词正文颜色（<c>#AARRGGBB</c>，默认与 Android 一致的 <c>#B3FFFFFF</c>）。
    /// 读取时经 <c>DesktopLyricSettings.Normalize()</c> 校验，非法颜色回退默认。
    /// </summary>
    public string DesktopLyricsTextColor { get; init; } = "#B3FFFFFF";

    /// <summary>桌面歌词高亮/已唱颜色（默认 Android 同款 <c>#FFFFE082</c>）。</summary>
    public string DesktopLyricsHighlightColor { get; init; } = "#FFFFE082";

    /// <summary>
    /// 桌面歌词黑底透明度 0..1（默认 0.3）。
    /// 注意与旧 <see cref="DesktopLyricsOpacity"/>（窗口整体不透明度 0.92）是两回事：旧字段保留不动，
    /// 这里只表示歌词窗口背景色本身的 alpha。
    /// </summary>
    public double DesktopLyricsBackgroundOpacity { get; init; } = 0.3;

    /// <summary>桌面歌词纵向位置比例（自屏幕顶部起算，0.1..0.95，默认 0.75；存比例不存像素）。</summary>
    public double DesktopLyricsPosYRatio { get; init; } = 0.75;

    /// <summary>锁定后窗口不吃鼠标、点击穿透桌面（默认关）。</summary>
    public bool DesktopLyricsLocked { get; init; }

    /// <summary>
    /// 行模式（<c>DesktopLyricLineMode</c>：0=单行、1=双行），默认双行。
    /// 存 int 以便老 JSON 容错；读取时经 <c>DesktopLyricSettings.Normalize()</c> 检查，未知值回退双行。
    /// </summary>
    public int DesktopLyricsLineMode { get; init; } = (int)DesktopLyricLineMode.DoubleLine;

    /// <summary>下载限速档位（KB/s，0 = 不限），对齐 Android DownloadLimits.SpeedStepsKbps。</summary>
    public int DownloadSpeedKbps { get; init; }

    /// <summary>下载并发上限（1..5，默认 2）。</summary>
    public int DownloadConcurrency { get; init; } = 2;

    public string AiEndpoint { get; init; } = "https://api.openai.com/v1";
    public string AiApiKey { get; init; } = "";
    public string AiModel { get; init; } = "gpt-4o-mini";

    /// <summary>
    /// 多模型配置（对齐 Android <c>LlmConfigStore.all_configs</c>）。为空时回落到旧三字段
    /// <see cref="AiEndpoint"/>/<see cref="AiApiKey"/>/<see cref="AiModel"/>，保证老 settings.json 可用。
    /// </summary>
    public IReadOnlyList<LlmConfig> AiConfigs { get; init; } = Array.Empty<LlmConfig>();

    public string AiCurrentConfigName { get; init; } = "默认配置";

    /// <summary>Agent 单轮最多几次工具调用，对齐 Android <c>AgentRunSettings.DEFAULT_MAX_TOOL_ROUNDS</c>。</summary>
    public int AiMaxToolRounds { get; init; } = AgentRunSettings.DefaultMaxToolRounds;

    /// <summary>auto/disabled/low/high/max。</summary>
    public string AiReasoningEffort { get; init; } = "disabled";

    /// <summary>长期记忆开关（ai_memory.json）。</summary>
    public bool AiMemoryEnabled { get; init; } = true;

    /// <summary>联网搜索开关（Android WebSearch 尚未移植，先留字段与 UI 占位）。</summary>
    public bool AiWebSearchEnabled { get; init; }

    /// <summary>
    /// 歌词规则设置（清洗 / 字符映射 / 艺人拆分 / 编辑字段可见性 / 默认格式），
    /// 对齐 Android <c>LyricoSettings</c>。老 settings.json 没有该节点时用默认值；
    /// 嵌套 record 由 System.Text.Json 直接填充（IReadOnlyList/IReadOnlyDictionary 均支持）。
    /// </summary>
    public LyricsSettings Lyrics { get; init; } = new();

    /// <summary>CatClaw Server（NAS 端）地址，如 <c>http://nas:8080/music</c>；空 = 未配置。</summary>
    public string CatClawServerUrl { get; init; } = "";

    /// <summary>CatClaw Server 可选 API Key（为空则不带 <c>X-Api-Key</c> 头）。</summary>
    public string CatClawServerApiKey { get; init; } = "";

    /// <summary>助手朗读（TTS）设置。</summary>
    public TtsSettings Tts { get; init; } = new();

    /// <summary>分页大小（1..1000，默认 <see cref="CatClawServerRules.DefaultPageSize"/> = 200）。</summary>
    public int CatClawServerPageSize { get; init; } = CatClawServerRules.DefaultPageSize;

    /// <summary>单次导入总量上限（默认 <see cref="CatClawServerRules.DefaultMaxSongs"/> = 20000），防服务端异常翻页。</summary>
    public int CatClawServerMaxSongs { get; init; } = CatClawServerRules.DefaultMaxSongs;

    /// <summary>CatClaw Server 自动同步间隔（分钟，0 = 关闭；见 <see cref="NetworkSyncRules"/>）。</summary>
    public int CatClawAutoSyncMinutes { get; init; }

    /// <summary>最近一次自动同步成功的时间（Unix 毫秒；0 = 从未同步）。</summary>
    public long CatClawLastSyncUnixMs { get; init; }

    /// <summary>
    /// 远程曲整首缓存（<c>remote-cache</c> 目录）上限（MB），默认 500；
    /// 读写时统一用 <see cref="AudioCacheRules.ClampSizeMb"/> 钳到 100..15000。
    /// </summary>
    public int RemoteCacheLimitMb { get; init; } = AudioCacheRules.DefaultCacheSizeMb;

    /// <summary>
    /// 播放队列快照（<c>QueueSnapshotCodec</c> 编码后的文本；空串 = 没有可恢复队列）。
    /// 只在队列或播放模式变化时由 PlayQueuePersistenceService 写入，**不含播放进度**。
    /// </summary>
    public string PlayQueueSnapshot { get; init; } = "";
}
