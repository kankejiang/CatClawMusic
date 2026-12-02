package com.catclaw.music.kt.core.playback

import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * 播放模式按钮的循环规则（2026-12-01 用户反馈回归）：
 * 私人漫游下点那颗 ∞ 应该切「单曲循环」，而不是弹漫游模式面板 —— 面板入口在歌名下方标签。
 * 这里钉住 [nextCycleMode] 的两套语义，防止下次又有人把 FM 分支拿去打开面板。
 */
class PlayModeCycleTest {

    @Test
    fun `普通模式按 列表循环 单曲循环 随机 循环`() {
        assertEquals(PlayMode.SingleRepeat, nextCycleMode(PlayMode.ListRepeat, isFmMode = false))
        assertEquals(PlayMode.Shuffle, nextCycleMode(PlayMode.SingleRepeat, isFmMode = false))
        assertEquals(PlayMode.ListRepeat, nextCycleMode(PlayMode.Shuffle, isFmMode = false))
        // 顺序播放不进环（FM/agent 设进来的档位），下一跳落到列表循环
        assertEquals(PlayMode.ListRepeat, nextCycleMode(PlayMode.Sequential, isFmMode = false))
    }

    @Test
    fun `私人漫游下只在无限与单曲循环之间切`() {
        assertEquals(PlayMode.SingleRepeat, nextCycleMode(PlayMode.Sequential, isFmMode = true))
        assertEquals(PlayMode.Sequential, nextCycleMode(PlayMode.SingleRepeat, isFmMode = true))
        // 其它档位（异常残留）也收敛到单曲循环，而不是随机/列表循环
        assertEquals(PlayMode.SingleRepeat, nextCycleMode(PlayMode.Shuffle, isFmMode = true))
        assertEquals(PlayMode.SingleRepeat, nextCycleMode(PlayMode.ListRepeat, isFmMode = true))
    }
}
