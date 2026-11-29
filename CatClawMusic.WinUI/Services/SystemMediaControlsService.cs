using System.Runtime.InteropServices;
using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using Microsoft.UI.Xaml;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using WinRT;

namespace CatClawMusic.WinUI.Services;

/// <summary>
/// 系统媒体控制（任务栏媒体弹窗 / 媒体键 / 蓝牙耳机按键）的桌面宿主接口。
/// 接口放在 WinUI Services 内，不往 Core 加新抽象 —— 它是平台能力，不是领域契约。
/// </summary>
public interface ISystemMediaControlsService : IDisposable
{
    /// <summary>SMTC 是否真的拿到了句柄；false 表示已静默降级（旧系统/异常），播放不受影响。</summary>
    bool IsAvailable { get; }

    /// <summary>用主窗口句柄接入 SMTC 并开始同步播放状态；重复调用无副作用。</summary>
    void Start(Window window);
}

/// <summary>
/// 把 <see cref="IPlaybackService"/> 的快照桥到 Windows SMTC：
/// 元数据（标题/歌手/专辑/封面）换歌时更新，播放状态变化时更新，
/// 时间轴按整秒节流推送（播放 tick 是 16ms，逐帧重建 TimelineProperties 没意义）。
///
/// 按钮方向相反：SMTC 的 Play/Pause/Stop/Next/Previous/Seek 一律转成 <see cref="IPlaybackService"/> 调用，
/// 与其他 UI 走同一条路径，不另建一套播放控制。
/// </summary>
public sealed class SystemMediaControlsService : ISystemMediaControlsService
{
    /// <summary>时间轴推送的最小间隔（秒）：位置变化超过它才 UpdateTimelineProperties。</summary>
    private const double TimelineStepSeconds = 1.0;

    private readonly IPlaybackService _playback;
    private readonly IUiDispatcher _ui;

    private SystemMediaTransportControls? _smtc;
    private bool _started;
    private int _lastSongId = -1;
    private bool _lastPlaying;
    private double _lastPositionSeconds = -1;
    private double _lastDurationSeconds = -1;
    private int _coverVersion;

    public SystemMediaControlsService(IPlaybackService playback, IUiDispatcher ui)
    {
        _playback = playback;
        _ui = ui;
    }

    public bool IsAvailable => _smtc is not null;

    public void Start(Window window)
    {
        if (_started) return;
        _started = true;

        try
        {
            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            SystemMediaTransportControls? smtc = TryCreateForWindow(hwnd);
            if (smtc is null)
            {
                App.Trace("SMTC unavailable: interop returned null");
                return;
            }

            smtc.IsEnabled = true;
            smtc.IsPlayEnabled = true;
            smtc.IsPauseEnabled = true;
            smtc.IsStopEnabled = true;
            smtc.IsNextEnabled = true;
            smtc.IsPreviousEnabled = true;
            smtc.ButtonPressed += OnButtonPressed;
            smtc.PlaybackPositionChangeRequested += OnPositionChangeRequested;

            _smtc = smtc;
            _playback.Changed += OnPlaybackChanged;
            Apply(_playback.Snapshot, force: true);
            App.Trace("SMTC attached");
        }
        catch (Exception ex)
        {
            // SMTC 在旧系统/无会话环境可能拿不到：静默降级，绝不影响播放与启动。
            App.Trace($"SMTC unavailable: {ex.Message}");
            _smtc = null;
        }
    }

    // ---------------------------------------------------------------------
    // WinUI 3 桌面没有 CoreWindow，SystemMediaTransportControls.GetForCurrentView()
    // 在桌面宿主会直接失败，必须走 ISystemMediaTransportControlsInterop.GetForWindow(hwnd)。
    // C#/WinRT 没有为这个接口生成静态助手类，所以：激活工厂 → 手调 vtable 槽位 6
    // （IUnknown 3 + IInspectable 3 之后才是 GetForWindow）→ 把 ABI 指针包回投影类型。
    // IID 取自 Windows SDK 的 SystemMediaTransportControlsInterop.h / inspectable.h。
    // ---------------------------------------------------------------------

    private static readonly Guid InteropIid = new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");

    private static readonly Guid InspectableIid = new("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90");

    private const string SctClassId = "Windows.Media.SystemMediaTransportControls";

    private const int VtblGetForWindowSlot = 6;

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        int length,
        out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetForWindowDelegate(IntPtr self, IntPtr appWindow, ref Guid riid, out IntPtr result);

    private static SystemMediaTransportControls? TryCreateForWindow(IntPtr hwnd)
    {
        IntPtr classId = IntPtr.Zero;
        IntPtr factory = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(SctClassId, SctClassId.Length, out classId) < 0) return null;

            Guid interopIid = InteropIid;
            if (RoGetActivationFactory(classId, ref interopIid, out factory) < 0 || factory == IntPtr.Zero) return null;

            IntPtr method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), VtblGetForWindowSlot * IntPtr.Size);
            if (method == IntPtr.Zero) return null;
            var getForWindow = Marshal.GetDelegateForFunctionPointer<GetForWindowDelegate>(method);

            // riid 传 IInspectable：QIF 对任何合规对象都成立，拿回后再用投影的 As<T> 转成运行时类。
            Guid requested = InspectableIid;
            if (getForWindow(factory, hwnd, ref requested, out IntPtr abi) < 0 || abi == IntPtr.Zero) return null;

            // FromAbi 接管该指针所有权，之后不再单独 Release。
            object inspectable = WinRT.MarshalInspectable<object>.FromAbi(abi);
            return inspectable.As<SystemMediaTransportControls>();
        }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (classId != IntPtr.Zero) WindowsDeleteString(classId);
        }
    }

    public void Dispose()
    {
        _playback.Changed -= OnPlaybackChanged;

        SystemMediaTransportControls? smtc = _smtc;
        _smtc = null;
        if (smtc is null) return;

        try
        {
            smtc.ButtonPressed -= OnButtonPressed;
            smtc.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
            smtc.IsEnabled = false;
        }
        catch
        {
            // 窗口销毁阶段 SMTC 可能已失效，退订失败无需上报。
        }
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot) => _ui.Post(() => Apply(snapshot));

    private void Apply(PlaybackSnapshot snapshot, bool force = false)
    {
        SystemMediaTransportControls? smtc = _smtc;
        if (smtc is null) return;

        Song? song = snapshot.CurrentSong;
        if (song is null)
        {
            if (!force && _lastSongId == 0 && !_lastPlaying) return;
            _lastSongId = 0;
            _lastPlaying = false;
            _lastPositionSeconds = -1;
            _lastDurationSeconds = -1;
            smtc.DisplayUpdater.ClearAll();
            smtc.DisplayUpdater.Update();
            smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            return;
        }

        if (force || song.Id != _lastSongId)
        {
            _lastSongId = song.Id;
            UpdateMetadata(smtc, song);
        }

        if (force || snapshot.IsPlaying != _lastPlaying)
        {
            _lastPlaying = snapshot.IsPlaying;
            smtc.PlaybackStatus = snapshot.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        }

        double duration = snapshot.DurationSeconds > 0 ? snapshot.DurationSeconds : song.DurationSeconds;
        double position = Math.Clamp(snapshot.PositionSeconds, 0, Math.Max(duration, 0));
        bool durationChanged = Math.Abs(duration - _lastDurationSeconds) >= 0.5;
        if (!force && !durationChanged && Math.Abs(position - _lastPositionSeconds) < TimelineStepSeconds) return;

        _lastPositionSeconds = position;
        _lastDurationSeconds = duration;
        var timeline = new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            EndTime = TimeSpan.FromSeconds(Math.Max(duration, 0)),
            MinSeekTime = TimeSpan.Zero,
            MaxSeekTime = TimeSpan.FromSeconds(Math.Max(duration, 0)),
            Position = TimeSpan.FromSeconds(position),
        };
        smtc.UpdateTimelineProperties(timeline);
    }

    private void UpdateMetadata(SystemMediaTransportControls smtc, Song song)
    {
        SystemMediaTransportControlsDisplayUpdater updater = smtc.DisplayUpdater;
        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Title = song.Title ?? "";
        updater.MusicProperties.Artist = song.Artist ?? "";
        updater.MusicProperties.AlbumTitle = song.Album ?? "";
        updater.Thumbnail = null;
        updater.Update();

        _ = UpdateThumbnailAsync(updater, song);
    }

    /// <summary>封面按「本地文件 / http(s) 直链」两种形态加载；失败只是没有封面，元数据照常。</summary>
    private async Task UpdateThumbnailAsync(SystemMediaTransportControlsDisplayUpdater updater, Song song)
    {
        int version = ++_coverVersion;
        string? path = song.CoverArtPath ?? song.RemoteCoverPath;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            RandomAccessStreamReference? thumbnail = null;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(path, UriKind.Absolute, out Uri? uri)) return;
                thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
            }
            else
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                thumbnail = RandomAccessStreamReference.CreateFromFile(file);
            }

            // 期间又换歌了就别把旧封面盖上去。
            if (version != _coverVersion || thumbnail is null) return;
            updater.Thumbnail = thumbnail;
            updater.Update();
        }
        catch
        {
            // 封面缺失/不可读不是错误：任务栏只显示文字元数据。
        }
    }

    private void OnButtonPressed(
        SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        // 事件可能不在 UI 线程；统一回 UI 线程再调播放服务。
        _ui.Post(() =>
        {
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    if (!_playback.Snapshot.IsPlaying) _playback.TogglePlayPause();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    if (_playback.Snapshot.IsPlaying) _playback.TogglePlayPause();
                    break;
                case SystemMediaTransportControlsButton.Stop:
                    // 播放服务没有独立的 Stop：先暂停再回到开头，等价于「停止」。
                    if (_playback.Snapshot.IsPlaying) _playback.TogglePlayPause();
                    _playback.SeekTo(0);
                    break;
                case SystemMediaTransportControlsButton.Next:
                    _playback.Next();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    _playback.Previous();
                    break;
            }
        });
    }

    private void OnPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
        => _ui.Post(() => _playback.SeekTo(Math.Max(0, args.RequestedPlaybackPosition.TotalSeconds)));
}
