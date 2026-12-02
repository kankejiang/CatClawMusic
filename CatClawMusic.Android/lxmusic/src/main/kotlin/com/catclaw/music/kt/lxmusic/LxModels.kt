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

/** 搜索/榜单/歌单的统一分组结果；`listJson` 是 lx 原始歌曲对象数组的 JSON。 */
data class LxSongGroup(
    val source: String,
    val listJson: String,
    val total: Int = 0,
    val allPage: Int = 1,
    val page: Int = 1,
    val limit: Int = 30,
)
