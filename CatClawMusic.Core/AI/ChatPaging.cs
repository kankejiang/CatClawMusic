namespace CatClawMusic.Core.AI;

/// <summary>
/// 聊天历史翻页的判据，逐条对齐 Android <c>core/ai/ChatPaging.kt</c>。
///
/// 抽出来的理由：那段代码以前挂在**消息数**上，只有来新消息时才顺带判一次「离最旧一条还有几条」，
/// 于是用户往上滚到顶什么都不发生 —— 得等 Yuki 回一句，更旧的历史才突然冒出来。
/// 改成滚动驱动后，这个判断会在每次可见项变化时跑，所以它必须是能单测的纯函数：
/// 边界差一条就是「翻页永远不触发」或「每帧都在翻」。
/// </summary>
public static class ChatPaging
{
    /// <summary>距离最旧一条还剩几条就开始预取 —— 留出这几条，滚到底之前下一页已经到位。</summary>
    public const int PrefetchThreshold = 3;

    /// <summary>
    /// <paramref name="lastVisibleIndex"/> 是最旧那一侧可见项的**下标**（列表倒序：index 0 = 最新）。
    /// 未布局时为 -1，此时不该触发翻页。
    /// </summary>
    public static bool ShouldLoadOlder(
        int lastVisibleIndex,
        int itemCount,
        int threshold = PrefetchThreshold) =>
        itemCount > 0 && lastVisibleIndex >= 0 && lastVisibleIndex >= itemCount - threshold;
}
