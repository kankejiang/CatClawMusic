package com.catclaw.music.kt.core.lyrics

/**
 * 译文 / 罗马音流合并（对齐 Lyrico `LyricoToLyrics.mergeByTime` 的做法并补上顺序兜底）。
 *
 * 为什么需要它：第三方歌词源（Lyrico 插件、网易云 tlyric/romalrc、下载来的合并 LRC）的三路
 * 时间轴常有整体偏移或个别行对不上，只按「绝对时间差 ≤300ms」配对会漏掉大量副行，
 * 表现就是「有些行有译文/罗马音，有些行没有」。
 *
 * 策略：
 * 1. 贪心按时间最近配对（±300ms，空字段优先、主行不重复占用）；
 * 2. 对仍然没配上、且副流是「稠密」的（副行数 ≥ 主行 60%）剩余行，按顺序补齐空位 ——
 *    时间轴整体平移的情况这样最稳；
 * 3. 稀疏副流（只翻译了部分行）绝不顺序硬配，避免把译文串到别的行。
 */
object LyricStreamMerger {

    private const val TIME_TOLERANCE_MS = 300L
    private const val DENSE_RATIO = 0.6

    fun merge(
        main: MutableList<LyricLine>,
        stream: List<LyricLine>?,
        isTranslation: Boolean,
    ) {
        if (stream.isNullOrEmpty() || main.isEmpty()) return
        val candidates = stream.filter { it.text.isNotBlank() && !isLyricsMetadataLine(it.text) }
        if (candidates.isEmpty()) return
        val mainIndices = main.indices.filter { !isLyricsMetadataLine(main[it].text) }
        if (mainIndices.isEmpty()) return

        val used = BooleanArray(main.size)
        val unresolved = mutableListOf<String>()
        for (item in candidates) {
            val best = mainIndices
                .filter { !used[it] && fieldEmpty(main[it], isTranslation) }
                .minByOrNull { kotlin.math.abs(main[it].startMs - item.startMs) }
                ?.takeIf { kotlin.math.abs(main[it].startMs - item.startMs) <= TIME_TOLERANCE_MS }
            if (best != null) {
                setField(main[best], item.text, isTranslation)
                used[best] = true
            } else {
                unresolved += item.text
            }
        }
        if (unresolved.isEmpty()) return

        // 稠密副流：时间轴整体偏移时按行序补空位（Lyrico 插件常见 ±1s 偏差）
        val emptyTargets = mainIndices.filter { !used[it] && fieldEmpty(main[it], isTranslation) }
        val dense = candidates.size * 100 >= mainIndices.size * (DENSE_RATIO * 100).toInt()
        if (dense && unresolved.size <= emptyTargets.size) {
            unresolved.zip(emptyTargets).forEach { (text, index) ->
                setField(main[index], text, isTranslation)
            }
        }
    }

    private fun fieldEmpty(line: LyricLine, isTranslation: Boolean): Boolean =
        if (isTranslation) line.translation.isNullOrBlank() else line.roma.isNullOrBlank()

    private fun setField(line: LyricLine, text: String, isTranslation: Boolean) {
        if (isTranslation) line.translation = text else line.roma = text
    }
}
