namespace CatClawMusic.Core.Lyrics;

/// <summary>
/// 标签编辑时展示哪些字段，逐项对齐 Android <c>lyrico/settings/LyricoSettings.kt</c> 的
/// <c>EditFieldVisibility</c>。可配的原因：不同人对「标签」关注点差别很大，
/// 全展示会让编辑页太长。
/// </summary>
public sealed record EditFieldVisibility
{
    public bool AlbumArtist { get; init; } = true;

    public bool Genre { get; init; } = true;

    public bool Date { get; init; } = true;

    public bool TrackNumber { get; init; } = true;

    public bool DiscNumber { get; init; }

    public bool Composer { get; init; }

    public bool Lyricist { get; init; }

    public bool Comment { get; init; }

    /// <summary>必显字段（标题/歌手/专辑）不走本配置：未知 key 一律可见（与 Android 相同）。</summary>
    public bool IsVisible(string key) => key switch
    {
        "albumArtist" => AlbumArtist,
        "genre" => Genre,
        "date" => Date,
        "trackNumber" => TrackNumber,
        "discNumber" => DiscNumber,
        "composer" => Composer,
        "lyricist" => Lyricist,
        "comment" => Comment,
        _ => true,
    };

    /// <summary>切换某个字段可见性；未知 key 返回自身（与 Android 相同）。</summary>
    public EditFieldVisibility Toggle(string key, bool enabled) => key switch
    {
        "albumArtist" => this with { AlbumArtist = enabled },
        "genre" => this with { Genre = enabled },
        "date" => this with { Date = enabled },
        "trackNumber" => this with { TrackNumber = enabled },
        "discNumber" => this with { DiscNumber = enabled },
        "composer" => this with { Composer = enabled },
        "lyricist" => this with { Lyricist = enabled },
        "comment" => this with { Comment = enabled },
        _ => this,
    };
}

/// <summary>
/// 歌词清理规则（写入标签前套用）。默认值与 Android 完全一致，对应「拿到一份网络歌词后
/// 常见的脏数据」：制作人员行、空行、尾部空白、全局标签行。
/// </summary>
public sealed record LyricsCleanupRules
{
    /// <summary>去掉「作词：xxx」「作曲：xxx」这类制作人员行（判定走 <see cref="LyricsTextRules.IsMetadataLine"/>）。</summary>
    public bool RemoveCreditLines { get; init; }

    /// <summary>去掉原文为空的行；译文为空但原文有内容的行会保留。</summary>
    public bool RemoveEmptyLines { get; init; } = true;

    /// <summary>去掉每行（含译文/罗马音）首尾空白。</summary>
    public bool TrimLines { get; init; } = true;

    /// <summary>去掉 <c>[ti:]</c>/<c>[ar:]</c>/<c>[al:]</c>/<c>[by:]</c>/<c>[re:]</c>/<c>[ve:]</c>/<c>[offset:]</c> 标签行。</summary>
    public bool RemoveMetadataTags { get; init; }

    /// <summary>
    /// 去掉重复时间戳。**注意**：Android 的 <c>applyTo</c> 里这个字段并未实际应用（字段存在但
    /// applier 忽略），Windows 按 Android 现状忠实移植 —— 本规则不参与 <see cref="LyricsRuleEngine.Clean"/>；
    /// 需要去重时显式调用 <see cref="LyricsRuleEngine.DedupeTimestamps"/>（Windows 预留）。
    /// </summary>
    public bool DedupeTimestamps { get; init; } = true;

    /// <summary>五条规则全关（Android 用同一判断做「省一次整篇拷贝」的短路）。</summary>
    public bool IsNoOp =>
        !RemoveCreditLines && !RemoveEmptyLines && !TrimLines && !RemoveMetadataTags && !DedupeTimestamps;
}

/// <summary>
/// 艺人拆分：<c>A/B</c>、<c>A &amp; B</c>、<c>A、B</c>、<c>A feat. B</c> 都拆成多个艺人。
/// </summary>
public sealed record ArtistSplitConfig
{
    /// <summary>默认分隔符（与 Android 相同：不含空格，空格太容易误拆）。</summary>
    public static IReadOnlyList<string> DefaultSeparators { get; } = Array.AsReadOnly(new[]
    {
        "/", "&", "、", "；", ";", "feat.", "ft.",
    });

    public bool Enabled { get; init; }

    /// <summary>作为分隔符的字符串（大小写不敏感匹配；空白项会被跳过）。</summary>
    public IReadOnlyList<string> Separators { get; init; } = DefaultSeparators;

    /// <summary>拆分后用哪个分隔符重新拼接。</summary>
    public string JoinSeparator { get; init; } = "/";
}

/// <summary>
/// 字符映射：把某些写法统一（常见于日文/繁简/全角）。按**最长键优先**替换，避免短键把长键拆坏
/// （与 Android <c>CharacterMapping.convert</c> 相同）。
/// </summary>
public sealed record CharacterMapping
{
    public static IReadOnlyDictionary<string, string> EmptyPairs { get; } =
        new Dictionary<string, string>(0);

    public bool Enabled { get; init; }

    /// <summary>源 → 目标。</summary>
    public IReadOnlyDictionary<string, string> Pairs { get; init; } = EmptyPairs;

    /// <summary>未启用/无映射时原样返回；空键跳过（Android 相同）。</summary>
    public string Convert(string? text)
    {
        if (text is null) return "";
        if (!Enabled || Pairs.Count == 0) return text;

        string result = text;
        foreach (KeyValuePair<string, string> pair in Pairs
                     .OrderByDescending(pair => pair.Key.Length))
        {
            if (pair.Key.Length == 0) continue;
            result = result.Replace(pair.Key, pair.Value, StringComparison.Ordinal);
        }
        return result;
    }
}

/// <summary>
/// Lyrico 侧全部设置的纯数据模型（持久化由 Data 层负责；JSON 键名照 Android
/// <c>LyricoSettingsCodec</c>：<c>editFields/cleanup/artistSplit/characterMapping/defaultLyricsFormat/defaultOverwrite</c>）。
/// </summary>
public sealed record LyricsSettings
{
    public EditFieldVisibility EditFields { get; init; } = new();

    public LyricsCleanupRules Cleanup { get; init; } = new();

    public ArtistSplitConfig ArtistSplit { get; init; } = new();

    public CharacterMapping CharacterMapping { get; init; } = new();

    /// <summary>
    /// 默认歌词格式。与 Android 一样用**大写 key 字符串**（<c>PLAIN</c>/<c>ENHANCED</c>/<c>VERBATIM</c>/<c>TTML</c>），
    /// 便于和 <see cref="LyricsFormatCatalog"/> 的持久化 key 互通；需要枚举时用
    /// <see cref="LyricsFormatCatalog.ParseOrDefault"/>。
    /// </summary>
    public string DefaultLyricsFormat { get; init; } = "PLAIN";

    /// <summary>批量任务默认是否覆盖已有歌词/封面。</summary>
    public bool DefaultOverwrite { get; init; }
}
