using CatClawMusic.Core.Abstractions;
using CatClawMusic.Core.Models;
using CatClawMusic.Core.Netease;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CatClawMusic.WinUI.ViewModels;

public sealed record OnlineTrackRow(
    string Id,
    string Title,
    string Artist,
    string Album,
    string DurationText,
    string? CoverUrl,
    string Badge,
    OnlineTrack Track);

public sealed record OnlinePlaylistRow(
    string Id,
    string Name,
    string? CoverUrl,
    string Description,
    string CountText);

public sealed record FmModeChoice(string Label, string Mode, string? SubMode);

public sealed record NeteaseUiState
{
    public bool Busy { get; init; }
    public string Message { get; init; } = "";
    public string? Error { get; init; }
    public bool LoggedIn { get; init; }
    public string AccountName { get; init; } = "";
    public string? AvatarUrl { get; init; }
    public string Hint { get; init; } = "登录后可同步我的歌单与红心；也可以只搜索和播放公开歌曲。";
    public IReadOnlyList<OnlineTrackRow> Tracks { get; init; } = Array.Empty<OnlineTrackRow>();
    public IReadOnlyList<OnlinePlaylistRow> Playlists { get; init; } = Array.Empty<OnlinePlaylistRow>();
    public string PlaylistTitle { get; init; } = "推荐歌单";
    public string TrackTitle { get; init; } = "在线歌曲";
    public string QualityText { get; init; } = "音质：极高 320k";
    public string LikeText { get; init; } = "红心当前歌曲";
    public bool CanLike { get; init; }
    public bool CurrentLiked { get; init; }
    public string CurrentTrackTitle { get; init; } = "";
    public string DownloadText { get; init; } = "下载当前";
    public bool DownloadBusy { get; init; }

    public bool HasTracks => Tracks.Count > 0;
    public bool HasPlaylists => Playlists.Count > 0;

    public static NeteaseUiState Empty => new();
}

/// <summary>
/// 在线音乐页 VM。搜索/歌单/登录都走 INeteaseService；播放时把在线曲目映射成
/// 领域 Song，再交给现有播放队列——不另造一套播放器。
/// </summary>
public sealed partial class NeteaseViewModel : ObservableObject
{
    private readonly INeteaseService _netease;
    private readonly INeteasePlaylistImporter _importer;
    private readonly IPlaybackService _playback;
    private readonly INavigationService _navigation;
    private readonly IUiDispatcher _ui;
    private readonly IDownloadService _downloads;

    private NeteaseUiState _state = NeteaseUiState.Empty;
    private OnlineTrack? _currentTrack;
    private bool _currentLiked;
    private string? _scrobbledTrackId;
    private double _maxPosition;
    private FmModeChoice _selectedFmMode;

    public IReadOnlyList<FmModeChoice> FmModes { get; }

    public FmModeChoice SelectedFmMode
    {
        get => _selectedFmMode;
        set => SetProperty(ref _selectedFmMode, value);
    }

    public NeteaseUiState State
    {
        get => _state;
        private set
        {
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AccountPillText));
        }
    }

    /// <summary>顶栏账号胶囊：已登录显示昵称，未登录显示「登录」（点击去「我的」tab）。</summary>
    public string AccountPillText => _state.LoggedIn && !string.IsNullOrWhiteSpace(_state.AccountName)
        ? _state.AccountName
        : "登录";

    public NeteaseViewModel(
        INeteaseService netease,
        INeteasePlaylistImporter importer,
        IPlaybackService playback,
        INavigationService navigation,
        IUiDispatcher ui,
        IDownloadService downloads)
    {
        _netease = netease;
        _importer = importer;
        _playback = playback;
        _navigation = navigation;
        _ui = ui;
        _downloads = downloads;
        FmModes = new[]
        {
            new FmModeChoice("私人漫游 · 默认", "DEFAULT", null),
            new FmModeChoice("私人漫游 · 熟悉", "FAMILIAR", null),
            new FmModeChoice("私人漫游 · 探索", "EXPLORE", null),
            new FmModeChoice("场景 · 伤感", "SCENE_RCMD", "NIGHT_EMO"),
            new FmModeChoice("场景 · 运动", "SCENE_RCMD", "EXERCISE"),
            new FmModeChoice("场景 · 助眠", "SCENE_RCMD", "SLEEP_HELP"),
            new FmModeChoice("场景 · 放松", "SCENE_RCMD", "RELAX"),
            new FmModeChoice("场景 · 欢快", "SCENE_RCMD", "CHEERFUL"),
            new FmModeChoice("场景 · 抒情", "SCENE_RCMD", "LYRICAL"),
            new FmModeChoice("场景 · 治愈", "SCENE_RCMD", "CURE"),
            new FmModeChoice("场景 · 专注", "SCENE_RCMD", "FOCUS"),
            new FmModeChoice("场景 · 情歌", "SCENE_RCMD", "SWEET"),
            new FmModeChoice("场景 · R&B", "SCENE_RCMD", "RHYTHM_BLUES"),
            new FmModeChoice("场景 · 下雨天", "SCENE_RCMD", "RAINY"),
            new FmModeChoice("场景 · 打游戏", "SCENE_RCMD", "GAMES"),
            new FmModeChoice("场景 · 说唱", "SCENE_RCMD", "RAP"),
            new FmModeChoice("场景 · K-Pop", "SCENE_RCMD", "K_POP"),
            new FmModeChoice("场景 · 宝藏原创", "SCENE_RCMD", "ORIGINAL_MUSICIAL"),
            new FmModeChoice("场景 · 电音", "SCENE_RCMD", "ELECTRONIC"),
            new FmModeChoice("场景 · 出行", "SCENE_RCMD", "COMMUTE"),
            new FmModeChoice("场景 · 洗澡", "SCENE_RCMD", "TAKE_SHOWER"),
            new FmModeChoice("场景 · 咖啡馆", "SCENE_RCMD", "COFFEE_SHOP"),
            new FmModeChoice("场景 · 摇滚", "SCENE_RCMD", "ROCK"),
            new FmModeChoice("场景 · 励志", "SCENE_RCMD", "INSPIRATIONAL"),
            new FmModeChoice("场景 · 华语", "SCENE_RCMD", "CHINESE"),
            new FmModeChoice("场景 · 欧美", "SCENE_RCMD", "ENGLISH"),
            new FmModeChoice("场景 · 粤语", "SCENE_RCMD", "YUEYU"),
            new FmModeChoice("场景 · 慢摇 DJ", "SCENE_RCMD", "MANYAO"),
            new FmModeChoice("场景 · 经典", "SCENE_RCMD", "JINGDIAN"),
            new FmModeChoice("场景 · 轻音乐", "SCENE_RCMD", "LIGHT"),
            new FmModeChoice("场景 · 国风", "SCENE_RCMD", "GUOFENG"),
            new FmModeChoice("场景 · 民谣", "SCENE_RCMD", "FOLK"),
            new FmModeChoice("场景 · 二次元", "SCENE_RCMD", "ACG"),
            new FmModeChoice("场景 · 古典", "SCENE_RCMD", "GUDIAN"),
            new FmModeChoice("场景 · 爵士", "SCENE_RCMD", "JAZZ"),
            new FmModeChoice("场景 · 日语", "SCENE_RCMD", "JAPANESE"),
            new FmModeChoice("场景 · 全球", "SCENE_RCMD", "GLOBAL"),
            new FmModeChoice("场景 · 法语", "SCENE_RCMD", "FRANCH"),
            new FmModeChoice("场景 · 蓝调", "SCENE_RCMD", "BLUE"),
            new FmModeChoice("场景 · 舞蹈", "SCENE_RCMD", "DANCE"),
            new FmModeChoice("场景 · 拉丁", "SCENE_RCMD", "LATIN"),
            new FmModeChoice("场景 · 放克", "SCENE_RCMD", "PUNK"),
            new FmModeChoice("场景 · 乡村乐", "SCENE_RCMD", "COUNTRY"),
            new FmModeChoice("场景 · 音乐剧", "SCENE_RCMD", "MUSICAL"),
            new FmModeChoice("场景 · 影视", "SCENE_RCMD", "YINGSHI"),
        };
        _selectedFmMode = FmModes[0];
        _playback.Changed += OnPlaybackChanged;
    }

    [RelayCommand]
    private void CycleQuality()
    {
        var quality = _netease.CycleQuality();
        Update(s => s with { QualityText = "音质：" + quality.DisplayName() });
    }

    [RelayCommand]
    private async Task ToggleLikeAsync()
    {
        if (_currentTrack is null)
        {
            Update(s => s with { Message = "先播放一首在线歌曲再点红心", Error = null });
            return;
        }
        bool next = !_currentLiked;
        var result = await _netease.LikeSongAsync(_currentTrack.Id, next).ConfigureAwait(true);
        if (result.Ok)
        {
            _currentLiked = next;
            Update(s => s with
            {
                CurrentLiked = next,
                LikeText = next ? "已红心" : "红心当前歌曲",
                Message = result.Message ?? (next ? "已加入红心" : "已取消红心"),
                Error = null,
            });
        }
        else
        {
            Update(s => s with { Message = result.Message ?? "红心操作失败", Error = result.Message });
        }
    }

    [RelayCommand]
    private async Task DownloadCurrentAsync()
    {
        if (_currentTrack is null)
        {
            Update(s => s with { Message = "先播放一首在线歌曲再下载", Error = null });
            return;
        }
        Update(s => s with { DownloadBusy = true, DownloadText = "下载中…", Error = null });
        try
        {
            string url = await _netease.ResolveStreamAsync(_currentTrack.Id).ConfigureAwait(true);
            string name = $"{_currentTrack.Title} - {_currentTrack.Artist}";
            var result = await _downloads.DownloadAsync(url, name).ConfigureAwait(true);
            Update(s => s with
            {
                DownloadBusy = false,
                DownloadText = result.Ok ? "已下载" : "下载当前",
                Message = result.Ok ? "已保存到：" + result.FilePath : "下载失败：" + result.Error,
                Error = result.Ok ? null : result.Error,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { DownloadBusy = false, DownloadText = "下载当前", Message = "下载失败：" + ex.Message, Error = ex.Message });
        }
    }

    private void OnPlaybackChanged(object? sender, PlaybackSnapshot snapshot)
    {
        var song = snapshot.CurrentSong;
        if (song is null || song.RemoteId is null || !song.RemoteId.StartsWith("netease:", StringComparison.Ordinal))
            return;

        string trackId = song.RemoteId["netease:".Length..];
        if (_currentTrack?.Id != trackId)
        {
            _currentTrack = new OnlineTrack(
                trackId,
                song.Title,
                song.Artist,
                song.Album,
                song.DurationSeconds,
                song.CoverArtPath,
                false,
                false);
            _currentLiked = false;
            _maxPosition = 0;
            Update(s => s with
            {
                CanLike = true,
                CurrentLiked = false,
                CurrentTrackTitle = song.Title,
                LikeText = "红心当前歌曲",
            });
        }

        _maxPosition = Math.Max(_maxPosition, snapshot.PositionSeconds);
        double threshold = snapshot.DurationSeconds > 0
            ? Math.Min(30, snapshot.DurationSeconds * 0.8)
            : 30;
        if (_scrobbledTrackId != trackId && _maxPosition >= threshold)
        {
            _scrobbledTrackId = trackId;
            _ = _netease.ScrobbleAsync(trackId, song.DurationSeconds);
        }
    }

    [RelayCommand]
    private void GoBack() => _navigation.GoBack();

    public async Task LoadAsync()
    {
        Update(s => s with { Busy = true, Error = null, Message = "正在读取网易云…" });
        try
        {
            var account = await _netease.RestoreSessionAsync().ConfigureAwait(true);
            Update(s => s with
            {
                LoggedIn = account is not null,
                AccountName = account?.Nickname ?? "",
                AvatarUrl = account?.AvatarUrl,
                QualityText = "音质：" + _netease.Quality.DisplayName(),
                Message = account is null ? "未登录，可搜索公开歌曲" : $"已登录：{account.Nickname}",
            });
            var playlists = await _netease.GetRecommendedPlaylistsAsync().ConfigureAwait(true);
            if (playlists.Count > 0)
            {
                Update(s => s with
                {
                    Playlists = playlists.Select(PlaylistRow).ToList(),
                    PlaylistTitle = "推荐歌单",
                    TrackTitle = "在线歌曲",
                    Busy = false,
                    Error = null,
                });
            }
            else
            {
                Update(s => s with
                {
                    Busy = false,
                    Error = _netease.LastError,
                });
            }
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "读取失败" });
        }
    }

    public async Task LoginCookieAsync(string cookie)
    {
        if (State.Busy) return;
        Update(s => s with { Busy = true, Error = null, Message = "正在验证 Cookie…" });
        try
        {
            var result = await _netease.LoginWithCookieAsync(cookie).ConfigureAwait(true);
            ApplyLogin(result);
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "登录失败" });
        }
    }

    public async Task LoginPasswordAsync(string account, string password)
    {
        if (State.Busy) return;
        Update(s => s with { Busy = true, Error = null, Message = "正在登录…" });
        try
        {
            var result = await _netease.LoginWithPasswordAsync(account, password).ConfigureAwait(true);
            ApplyLogin(result);
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "登录失败" });
        }
    }

    public async Task SendSmsAsync(string phone)
    {
        if (State.Busy) return;
        Update(s => s with { Busy = true, Error = null, Message = "正在发送验证码…" });
        try
        {
            var result = await _netease.SendSmsCodeAsync(phone).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Message = result.Message ?? (result.Ok ? "验证码已发送" : "发送失败"),
                Error = result.Ok ? null : result.Message,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "发送失败" });
        }
    }

    public async Task LoginSmsAsync(string phone, string code)
    {
        if (State.Busy) return;
        Update(s => s with { Busy = true, Error = null, Message = "正在登录…" });
        try
        {
            var result = await _netease.LoginWithSmsAsync(phone, code).ConfigureAwait(true);
            ApplyLogin(result);
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "登录失败" });
        }
    }

    public async Task LogoutAsync()
    {
        if (State.Busy) return;
        await _netease.LogoutAsync().ConfigureAwait(true);
        Update(s => s with
        {
            LoggedIn = false,
            AccountName = "",
            AvatarUrl = null,
            Message = "已退出登录",
            Error = null,
        });
    }

    public async Task SearchSongsAsync(string keyword)
    {
        if (State.Busy) return;
        if (string.IsNullOrWhiteSpace(keyword))
        {
            Update(s => s with { Error = "请输入搜索关键词" });
            return;
        }
        Update(s => s with { Busy = true, Error = null, Message = "正在搜索歌曲…" });
        try
        {
            var tracks = await _netease.SearchSongsAsync(keyword).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Tracks = tracks is null ? new List<OnlineTrackRow>() : tracks.Select(TrackRow).ToList(),
                TrackTitle = tracks is null ? "搜索结果" : $"搜索歌曲：{keyword.Trim()}",
                Message = tracks is null ? "搜索失败" : $"找到 {tracks.Count} 首",
                Error = tracks is null ? _netease.LastError : null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "搜索失败" });
        }
    }

    public async Task SearchPlaylistsAsync(string keyword)
    {
        if (State.Busy) return;
        if (string.IsNullOrWhiteSpace(keyword))
        {
            Update(s => s with { Error = "请输入搜索关键词" });
            return;
        }
        Update(s => s with { Busy = true, Error = null, Message = "正在搜索歌单…" });
        try
        {
            var playlists = await _netease.SearchPlaylistsAsync(keyword).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Playlists = playlists.Select(PlaylistRow).ToList(),
                PlaylistTitle = $"搜索歌单：{keyword.Trim()}",
                Message = $"找到 {playlists.Count} 个歌单",
                Error = playlists.Count == 0 ? _netease.LastError : null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "搜索失败" });
        }
    }

    public async Task LoadMyPlaylistsAsync()
    {
        if (State.Busy) return;
        Update(s => s with { Busy = true, Error = null, Message = "正在读取我的歌单…" });
        try
        {
            var playlists = await _netease.GetUserPlaylistsAsync().ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Playlists = playlists.Select(PlaylistRow).ToList(),
                PlaylistTitle = "我的歌单",
                Message = playlists.Count == 0 ? "没有歌单或登录已失效" : $"共 {playlists.Count} 个歌单",
                Error = playlists.Count == 0 ? _netease.LastError : null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "读取失败" });
        }
    }

    [RelayCommand]
    private async Task ChooseFmModeAsync(FmModeChoice? choice)
    {
        if (choice is null) return;
        SelectedFmMode = choice;
        await LoadPrivateFmAsync().ConfigureAwait(true);
    }

    public async Task LoadPrivateFmAsync()
    {
        if (State.Busy) return;
        Update(s => s with { Busy = true, Error = null, Message = "正在获取私人 FM…" });
        try
        {
            var tracks = await _netease.GetPrivateFmAsync(SelectedFmMode.Mode, SelectedFmMode.SubMode).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Tracks = tracks.Select(TrackRow).ToList(),
                TrackTitle = "私人 FM",
                Message = tracks.Count == 0 ? "没有更多推荐" : $"推荐 {tracks.Count} 首",
                Error = tracks.Count == 0 ? _netease.LastError : null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "获取失败" });
        }
    }

    public async Task OpenPlaylistAsync(string playlistId)
    {
        if (State.Busy || playlistId.Length == 0) return;
        var playlist = State.Playlists.FirstOrDefault(p => p.Id == playlistId);
        Update(s => s with
        {
            Busy = true,
            Error = null,
            Message = $"正在读取{playlist?.Name ?? "歌单"}…",
        });
        try
        {
            var tracks = await _netease.GetPlaylistTracksAsync(playlistId).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Tracks = tracks.Select(TrackRow).ToList(),
                TrackTitle = playlist?.Name ?? "歌单",
                Message = tracks.Count == 0 ? "歌单为空或读取失败" : $"{tracks.Count} 首",
                Error = tracks.Count == 0 ? _netease.LastError : null,
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "读取歌单失败" });
        }
    }

    /// <summary>
    /// 粘贴歌单链接/ID 打开歌单（Android NeteasePlaylistLink 的入口）：
    /// 支持纯 ID、网页链接、分享短链与分享文案，解析规则在 Core/Netease/NeteasePlaylistLink。
    /// </summary>
    public async Task OpenPlaylistLinkAsync(string raw)
    {
        if (State.Busy) return;
        string? playlistId = NeteasePlaylistLink.Parse(raw);
        if (playlistId is null)
        {
            Update(s => s with
            {
                Error = "链接里没有歌单 ID",
                Message = "请粘贴歌单链接、分享文案或纯数字 ID",
            });
            return;
        }
        await OpenPlaylistAsync(playlistId).ConfigureAwait(true);
    }

    /// <summary>
    /// 把链接框里的原始文本（链接/分享文案/纯 ID）导入成本地歌单
    /// （Android <c>NeteasePlaylistImporter</c>）：本地已有曲目直接引用，缺失曲目入库为在线曲。
    /// </summary>
    public async Task ImportPlaylistLinkAsync(string raw)
    {
        if (State.Busy) return;
        await ImportCoreAsync(raw).ConfigureAwait(true);
    }

    /// <summary>把当前列表里的某个在线歌单导入本地库（歌单行的「导入」按钮）。</summary>
    public async Task ImportPlaylistAsync(string playlistId)
    {
        if (State.Busy || playlistId.Length == 0) return;
        await ImportCoreAsync(playlistId).ConfigureAwait(true);
    }

    private async Task ImportCoreAsync(string rawInput)
    {
        Update(s => s with { Busy = true, Error = null, Message = "正在导入歌单到本地…" });
        try
        {
            NeteasePlaylistImportSummary result = await _importer.ImportAsync(
                rawInput,
                (done, total) => _ui.Post(() =>
                    Update(s => s with { Message = $"正在导入歌单… {done}/{total}" })),
                CancellationToken.None).ConfigureAwait(true);
            Update(s => s with
            {
                Busy = false,
                Message = ImportMessage(result),
                Error = result.IsSuccess ? null : result.Error ?? "导入失败",
            });
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "导入失败" });
        }
    }

    private static string ImportMessage(NeteasePlaylistImportSummary result) => result.Outcome switch
    {
        NeteasePlaylistImportOutcome.Success =>
            $"已导入到本地歌单「{result.PlaylistName}」：{result.Imported} 首" +
            $"（本地命中 {result.LocalMatched}，新增在线 {result.OnlineAdded}）" +
            (result.Skipped > 0 ? $"，跳过 {result.Skipped} 首" : ""),
        NeteasePlaylistImportOutcome.InvalidLink => "链接里没有歌单 ID，请粘贴歌单链接、分享文案或纯数字 ID",
        NeteasePlaylistImportOutcome.FetchFailed => "取不到歌单：链接可能失效，或该歌单需要登录",
        NeteasePlaylistImportOutcome.EmptyPlaylist => "这个歌单是空的",
        _ => "导入失败" + (string.IsNullOrWhiteSpace(result.Error) ? "" : "：" + result.Error),
    };

    public async Task<bool> PlayTrackAsync(OnlineTrack track)    {
        if (State.Busy) return false;
        Update(s => s with { Busy = true, Error = null, Message = $"正在解析《{track.Title}》…" });
        try
        {
            string streamUrl = await _netease.ResolveStreamAsync(track.Id).ConfigureAwait(true);
            string? lyricsPath = await _netease.GetLyricsFileAsync(track.Id).ConfigureAwait(true);
            var song = new Song
            {
                Id = SongIdFor(track.Id),
                Title = track.Title,
                Artist = track.Artist,
                Album = track.Album,
                DurationSeconds = track.DurationSeconds,
                FilePath = streamUrl,
                CoverArtPath = track.CoverUrl,
                LyricsPath = lyricsPath,
                Source = SongSource.Cache,
                Protocol = ProtocolType.WebDAV,
                RemoteId = "netease:" + track.Id,
            };
            await _playback.PlayAsync(new[] { song }, 0).ConfigureAwait(true);
            _currentTrack = track;
            _currentLiked = false;
            _maxPosition = 0;
            Update(s => s with
            {
                Busy = false,
                Message = $"正在播放：{track.Title}",
                Error = null,
                CanLike = true,
                CurrentLiked = false,
                CurrentTrackTitle = track.Title,
                LikeText = "红心当前歌曲",
                QualityText = "音质：" + _netease.Quality.DisplayName(),
            });
            _ui.Post(() => _navigation.Navigate(AppRoute.NowPlaying));
            return true;
        }
        catch (Exception ex)
        {
            Update(s => s with { Busy = false, Error = ex.Message, Message = "播放失败" });
            return false;
        }
    }

    private void ApplyLogin(NeteaseLoginResult result)
    {
        if (!result.Ok || result.Account is null)
        {
            Update(s => s with
            {
                Busy = false,
                LoggedIn = false,
                Error = result.Message ?? "登录失败",
                Message = "登录失败",
            });
            return;
        }
        Update(s => s with
        {
            Busy = false,
            LoggedIn = true,
            AccountName = result.Account.Nickname,
            AvatarUrl = result.Account.AvatarUrl,
            Error = null,
            Message = $"已登录：{result.Account.Nickname}",
        });
        _ = LoadMyPlaylistsAsync();
    }

    private static int SongIdFor(string id)
    {
        if (!long.TryParse(id, out long value) || value <= 0 || value > int.MaxValue) return -1;
        return -(int)value;
    }

    private static OnlineTrackRow TrackRow(OnlineTrack track) => new(
        track.Id,
        track.Title,
        track.Artist,
        track.Album,
        track.DurationText,
        track.CoverUrl,
        track.Blocked ? "不可用" : track.Vip ? "VIP" : "",
        track);

    private static OnlinePlaylistRow PlaylistRow(OnlinePlaylist playlist) => new(
        playlist.Id,
        playlist.Name,
        playlist.CoverUrl,
        playlist.Description ?? "",
        $"{playlist.SongCount} 首");

    private void Update(Func<NeteaseUiState, NeteaseUiState> mutate) => State = mutate(State);
}
