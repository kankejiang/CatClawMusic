package com.catclaw.music.kt.lxmusic

/** lx 的一个内置音乐源。 */
data class LxSourceInfo(
    val id: String,
    val name: String,
    /** 是否支持搜索（当前五源都支持） */
    val search: Boolean = true,
    val leaderboard: Boolean = true,
    val songList: Boolean = true,
    val lyric: Boolean = true,
    val pic: Boolean = true,
)

