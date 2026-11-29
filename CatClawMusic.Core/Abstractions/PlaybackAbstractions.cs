using CatClawMusic.Core.Equalizer;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Playback;

namespace CatClawMusic.Core.Abstractions;

/// <summary>播放器对 UI 暴露的唯一快照；不可变，整对象替换。</summary>
public sealed record PlaybackSnapshot
{
    public Song? CurrentSong { get; init; }
    public IReadOnlyList<Song> Queue { get; init; } = Array.Empty<Song>();
    public int CurrentIndex { get; init; } = -1;
    public bool IsPlaying { get; init; }
    public double PositionSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public PlayMode Mode { get; init; } = PlayMode.ListRepeat;
    public IReadOnlyList<float> Spectrum { get; init; } = Array.Empty<float>();
    public string Diagnostics { get; init; } = "";
    public float Volume { get; init; } = 0.8f;

    /// <summary>播放器级睡眠定时；关闭页面后仍按秒推进，页面只读这份状态。</summary>
    public SleepTimerRules.State SleepTimer { get; init; } = new();
}

/// <summary>
/// 播放服务接口。实现放 Data（NAudio WASAPI）；ViewModel 只调这里，
/// 永远看不到 WaveOut/Reader/队列内部。
/// </summary>
public interface IPlaybackService : IDisposable
{
    PlaybackSnapshot Snapshot { get; }

    /// <summary>状态与播放 tick 的统一出口；实现负责切到 UI 线程。</summary>
    event EventHandler<PlaybackSnapshot>? Changed;

    Task PlayAsync(IReadOnlyList<Song> songs, int startIndex, CancellationToken ct = default);
    void TogglePlayPause();
    void Next();
    void Previous();
    void SeekTo(double seconds);
    void CycleMode();
    void SetMode(PlayMode mode);
    void SetVolume(float volume);

    /// <summary>
    /// 播放页可见时把位置快照提到 16ms（Android PlayingViewModel.positionMs 同规则），
    /// 离开页面后降回 250ms，避免后台空转。其他状态变化仍会立即 Publish。
    /// </summary>
    void SetSurfaceVisible(bool visible);

    /// <summary>启动播放器级睡眠定时；倒计时、淡出与「等当前曲结束」都在播放服务内完成。</summary>
    void StartSleepTimer(int minutes, bool stopAfterSong, bool fadeOut);

    /// <summary>取消睡眠定时，并把播放音量恢复到用户音量（不留下淡出尾巴）。</summary>
    void CancelSleepTimer();
    void SetEqualizer(bool enabled, IReadOnlyList<double> gains);

    /// <summary>
    /// 音效面板（低音增强/响度补偿/虚拟环绕/淡入淡出）统一入口。
    /// 低音/响度受均衡器总开关约束，环绕与淡入淡出独立；
    /// 默认全关 = 不改变听感（对齐 Android AudioFxSettings）。
    /// </summary>
    void SetSoundEffects(SoundEffectsSettings settings);
    void PlayAt(int index);
    void RemoveFromQueue(int songId);
    void ClearQueue();

    /// <summary>重排队列；只动 timeline，不打断当前曲（Android moveInQueue 等价）。</summary>
    bool MoveInQueue(int from, int to);

    /// <summary>
    /// 往队列追加歌曲（Android PlayQueue.addNext / addToEnd 等价）：
    /// <paramref name="nextUp"/> 为 true 插到当前曲之后，否则追加到末尾。
    /// 只动队列，不打断当前播放；空队列返回 false，由调用方决定是否直接起播。
    /// </summary>
    bool Enqueue(Song song, bool nextUp);
}

public enum AppRoute
{
    Library,
    LibraryList,
    AlbumDetail,
    ArtistDetail,
    Discover,
    SongDetail,
    Downloads,
    Batch,
    Playlists,
    PlaylistDetail,
    NowPlaying,
    FullLyrics,
    Queue,
    Settings,
    SettingsSection,
    Backup,
    Statistics,
    Remote,
    Online,
    Assistant,
    SongTools,
}

/// <summary>专辑/艺人二级页的导航参数；只含领域 id，不携带任何 UI 对象。</summary>
public enum LibraryDetailKind
{
    Album,
    Artist,
}

public sealed record LibraryDetailTarget(LibraryDetailKind Kind, int Id);

public interface INavigationService
{
    void Navigate(AppRoute route, object? parameter = null);
    void GoBack();
    bool CanGoBack { get; }
}

public interface IFolderPickerService
{
    Task<string?> PickFolderAsync(CancellationToken ct = default);
}

public interface IFilePickerService
{
    Task<string?> PickFileAsync(string[] extensions, string? startPath = null, CancellationToken ct = default);
}

/// <summary>UI 线程调度抽象；VM 不引用 DispatcherQueue。</summary>
public interface IUiDispatcher
{
    bool HasThreadAccess { get; }
    void Post(Action action);
}

/// <summary>应用数据目录；测试可用临时目录覆盖。</summary>
public interface IAppPaths
{
    string DataDirectory { get; }
    string DatabasePath { get; }
    string CoversDirectory { get; }
    string SettingsPath { get; }
    string LogsDirectory { get; }
}
