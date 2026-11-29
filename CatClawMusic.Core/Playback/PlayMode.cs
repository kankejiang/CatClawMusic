namespace CatClawMusic.Core.Playback;

/// <summary>顺序即队列快照里持久化的名字，不要调整。</summary>
public enum PlayMode
{
    Sequential,
    Shuffle,
    SingleRepeat,
    ListRepeat,
}
