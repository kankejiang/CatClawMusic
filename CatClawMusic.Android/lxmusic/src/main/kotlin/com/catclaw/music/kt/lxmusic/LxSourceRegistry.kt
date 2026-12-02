package com.catclaw.music.kt.lxmusic

/**
 * 内置源注册表。与 lx `src/utils/musicSdk/index.js` 的 `sources` 保持一致。
 *
 * 注意：本版本 lx 的内置源只提供搜索/榜单/歌单/歌词/封面，**取链依赖用户音源脚本**。
 */
object LxSourceRegistry {
    val ALL: List<LxSourceInfo> = listOf(
        LxSourceInfo("kw", "酷我音乐"),
        LxSourceInfo("kg", "酷狗音乐"),
        LxSourceInfo("tx", "QQ音乐"),
        LxSourceInfo("wy", "网易音乐"),
        LxSourceInfo("mg", "咪咕音乐"),
    )

    fun byId(id: String): LxSourceInfo? = ALL.firstOrNull { it.id == id }

    fun ids(): List<String> = ALL.map { it.id }
}
