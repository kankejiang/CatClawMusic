using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Playback;

/// <summary>
/// 播放队列，行为逐条对齐 Android <c>core/playback/PlayQueue.kt</c>：
/// 双列表（原始 / 洗牌）+ 索引历史栈（上一曲走历史而非 index-1）+ 随机模式复用同一份洗牌序循环，
/// 直到用户再次洗牌；空闲时开启随机从随机起点开始而不是列表第一首。
/// </summary>
public sealed class PlayQueue
{
    private readonly List<Song> _original = new();
    private readonly List<Song> _shuffled = new();
    private readonly List<int> _history = new();
    private readonly Dictionary<int, int> _songIdToIndex = new();
    private readonly Random _random;
    private int _currentIndex = -1;
    private PlayMode _mode = PlayMode.ListRepeat;
    private bool _restoring;

    public PlayQueue(Random? random = null)
    {
        _random = random ?? new Random();
    }

    /// <summary>
    /// 私人漫游（FM）电台模式：激活时只允许「单曲循环 ↔ 无限（Sequential）」切换，
    /// 随机/列表循环禁用。播放页模式按钮据此显示「无限」。
    /// </summary>
    public bool IsFmMode { get; set; }

    public PlayMode PlayMode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            var playing = CurrentSong;
            _mode = value;
            // 历史栈里存的是旧模式列表的下标，切完模式全部错位 —— 清掉
            _history.Clear();
            if (value == PlayMode.Shuffle)
            {
                if (!_restoring)
                {
                    _shuffled.Clear();
                    _shuffled.AddRange(Shuffle(_original, _random));
                }
                if (playing is null)
                {
                    if (!_restoring && _shuffled.Count > 0)
                        _currentIndex = _random.Next(_shuffled.Count);
                }
                else
                {
                    int idx = IndexOfShuffled(playing.Id);
                    if (idx == 0)
                    {
                        _currentIndex = 0;
                    }
                    else if (idx > 0)
                    {
                        var song = _shuffled[idx];
                        _shuffled.RemoveAt(idx);
                        _shuffled.Insert(0, song);
                        _currentIndex = 0;
                    }
                    else
                    {
                        _shuffled.Insert(0, playing);
                        _currentIndex = 0;
                    }
                }
            }
            else if (playing is not null && _songIdToIndex.TryGetValue(playing.Id, out int originalIndex))
            {
                _currentIndex = originalIndex;
            }
        }
    }

    public int CurrentIndex => _currentIndex;

    public Song? CurrentSong
    {
        get
        {
            if (_currentIndex < 0) return null;
            var list = ActiveList();
            return _currentIndex < list.Count ? list[_currentIndex] : null;
        }
    }

    public void SetSongs(IEnumerable<Song> songs)
    {
        _original.Clear();
        _original.AddRange(songs);
        _shuffled.Clear();
        _currentIndex = -1;
        _history.Clear();
        RebuildIndex();
        if (_mode == PlayMode.Shuffle) EnableShuffle();
    }

    /// <summary>跨进程重启恢复：持久化列表本身就是期望顺序，随机模式下即洗牌顺序，不再重洗。</summary>
    public void RestorePersisted(IReadOnlyList<Song> songs, int currentIndex, PlayMode mode)
    {
        _original.Clear();
        _original.AddRange(songs);
        _shuffled.Clear();
        if (mode == PlayMode.Shuffle) _shuffled.AddRange(songs);
        _currentIndex = -1;
        _history.Clear();
        RebuildIndex();
        _restoring = true;
        try
        {
            PlayMode = mode;
        }
        finally
        {
            _restoring = false;
        }
        _currentIndex = currentIndex >= 0 && currentIndex < songs.Count ? currentIndex : -1;
    }

    public void EnableShuffle()
    {
        if (_original.Count == 0)
        {
            _shuffled.Clear();
            _currentIndex = -1;
            _history.Clear();
            return;
        }

        var playing = CurrentSong;
        _shuffled.Clear();
        _shuffled.AddRange(Shuffle(_original, _random));
        _history.Clear();

        _currentIndex = playing is not null
            ? Math.Max(0, IndexOfShuffled(playing.Id))
            : _random.Next(_shuffled.Count);
    }

    public Song? Next()
    {
        if (_original.Count == 0) return null;
        if (_currentIndex >= 0) _history.Add(_currentIndex);
        int? next = NextIndex();
        if (next is null) return null;
        _currentIndex = next.Value;
        var song = CurrentSong;
        if (song is null) _currentIndex = -1;
        return song;
    }

    public Song? Previous()
    {
        if (_history.Count == 0) return CurrentSong;
        int idx = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        var list = ActiveList();
        if (idx < 0 || idx >= list.Count) return CurrentSong;
        _currentIndex = idx;
        return CurrentSong;
    }

    /// <summary>预览下一首（不推进位置），用于预缓冲；随机模式只预览当前洗牌序里的下一首，不触发重洗。</summary>
    public Song? PeekNextSong() => UpcomingSongs(1).FirstOrDefault();

    /// <summary>接下来 N 首（不改变队列状态）。</summary>
    public IReadOnlyList<Song> UpcomingSongs(int count = 3)
    {
        var result = new List<Song>();
        if (_original.Count == 0 || _currentIndex < 0) return result;
        var list = ActiveList();
        if (list.Count == 0 || _currentIndex >= list.Count) return result;

        int peek = _currentIndex;
        for (int i = 0; i < count; i++)
        {
            if (_mode == PlayMode.SingleRepeat)
            {
                if (peek < list.Count) result.Add(list[peek]);
                continue;
            }
            peek++;
            if (peek >= list.Count)
            {
                if (_mode == PlayMode.ListRepeat || _mode == PlayMode.Shuffle)
                {
                    peek = 0;
                }
                else
                {
                    return result;
                }
            }
            if (peek < list.Count) result.Add(list[peek]);
        }
        return result;
    }

    /// <summary>用户手动点歌（按 id）。</summary>
    public void SelectSong(int songId)
    {
        if (_currentIndex >= 0) _history.Add(_currentIndex);
        if (_mode == PlayMode.Shuffle && _shuffled.Count > 0)
        {
            _currentIndex = IndexOfShuffled(songId);
        }
        else
        {
            _currentIndex = _songIdToIndex.TryGetValue(songId, out int idx) ? idx : -1;
        }
    }

    /// <summary>按当前生效列表的下标选歌，供 UI 列表直接起播。</summary>
    public bool SelectAt(int index)
    {
        var list = ActiveList();
        if (index < 0 || index >= list.Count) return false;
        if (_currentIndex >= 0) _history.Add(_currentIndex);
        _currentIndex = index;
        return true;
    }

    /// <summary>末尾追加（私人漫游续播用）：不改变当前索引与播放位置。</summary>
    public void AppendAll(IEnumerable<Song> songs)
    {
        var incoming = songs.ToList();
        if (incoming.Count == 0) return;
        _original.AddRange(incoming);
        if (_mode == PlayMode.Shuffle) _shuffled.AddRange(incoming);
        RebuildIndex();
    }

    /// <summary>原位替换某首歌（直链升级用）：id 不变，只换数据。</summary>
    public void ReplaceSong(int id, Song newSong)
    {
        int i = _original.FindIndex(s => s.Id == id);
        if (i >= 0) _original[i] = newSong;
        int j = _shuffled.FindIndex(s => s.Id == id);
        if (j >= 0) _shuffled[j] = newSong;
        RebuildIndex();
    }

    /// <summary>下一首播放：插到当前之后。</summary>
    public void AddNext(Song song)
    {
        if (_currentIndex >= 0 && _currentIndex + 1 < _original.Count)
            _original.Insert(_currentIndex + 1, song);
        else
            _original.Add(song);

        if (_shuffled.Count > 0)
        {
            int at = Math.Clamp(_currentIndex + 1, 0, _shuffled.Count);
            _shuffled.Insert(at, song);
        }
        RebuildIndex();
    }

    public void AddToEnd(Song song)
    {
        _original.Add(song);
        if (_shuffled.Count > 0) _shuffled.Add(song);
        RebuildIndex();
    }

    /// <summary>移除歌曲；移除的是当前曲时索引自动指向同位置的下一首。</summary>
    public bool RemoveSong(int songId)
    {
        int idx = _original.FindIndex(s => s.Id == songId);
        if (idx < 0) return false;
        bool wasCurrent = idx == _currentIndex;
        _original.RemoveAt(idx);
        int shuffledIdx = _shuffled.FindIndex(s => s.Id == songId);
        if (shuffledIdx >= 0) _shuffled.RemoveAt(shuffledIdx);

        if (idx < _currentIndex)
        {
            _currentIndex--;
        }
        else if (wasCurrent)
        {
            _currentIndex = _currentIndex >= _original.Count
                ? (_original.Count > 0 ? 0 : -1)
                : _currentIndex;
        }
        RebuildIndex();
        return true;
    }

    /// <summary>
    /// 拖动排序：把**当前生效列表**里的 from 挪到 to。
    /// 随机模式下生效列表是洗牌序，原始列表不动。移动后按 id 重新定位当前曲，历史栈清空。
    /// </summary>
    public bool MoveSong(int from, int to)
    {
        var list = ActiveList();
        if (from < 0 || from >= list.Count || to < 0 || to >= list.Count || from == to) return false;
        int? playingId = CurrentSong?.Id;
        var moved = list[from];
        list.RemoveAt(from);
        list.Insert(to, moved);
        if (playingId is not null)
        {
            int idx = list.FindIndex(s => s.Id == playingId.Value);
            if (idx >= 0) _currentIndex = idx;
        }
        _history.Clear();
        RebuildIndex();
        return true;
    }

    public IReadOnlyList<Song> Songs() => ActiveList().ToList();

    public bool ContainsSong(int songId) => ActiveList().Any(s => s.Id == songId);

    public PlayQueueSnapshot Snapshot() => new(ActiveList().ToList(), _currentIndex, _mode);

    public sealed record PlayQueueSnapshot(IReadOnlyList<Song> Songs, int CurrentIndex, PlayMode Mode);

    private List<Song> ActiveList() =>
        _mode == PlayMode.Shuffle && _shuffled.Count > 0 ? _shuffled : _original;

    private int? NextIndex()
    {
        var list = ActiveList();
        if (_mode == PlayMode.SingleRepeat)
        {
            return _currentIndex >= 0 && _currentIndex < list.Count
                ? _currentIndex
                : (list.Count > 0 ? 0 : null);
        }
        int next = _currentIndex + 1;
        if (next >= list.Count)
        {
            if (_mode == PlayMode.ListRepeat || _mode == PlayMode.Shuffle) next = 0;
            else return null;
        }
        return next;
    }

    private int IndexOfShuffled(int songId) => _shuffled.FindIndex(s => s.Id == songId);

    private void RebuildIndex()
    {
        _songIdToIndex.Clear();
        for (int i = 0; i < _original.Count; i++) _songIdToIndex[_original[i].Id] = i;
    }

    /// <summary>Fisher-Yates，与 Kotlin 侧实现等价；随机源可注入以便测试。</summary>
    public static List<Song> Shuffle(IReadOnlyList<Song> list, Random random)
    {
        var result = list.ToList();
        for (int i = result.Count - 1; i >= 1; i--)
        {
            int j = random.Next(i + 1);
            (result[i], result[j]) = (result[j], result[i]);
        }
        return result;
    }
}
