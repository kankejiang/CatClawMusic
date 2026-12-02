package com.catclaw.music.kt.lxmusic.scripts

/**
 * 用户音源脚本的元信息与源码。
 *
 * 字段与 lx 脚本头部注释解析出来的信息一致；[script] 是原始 JS。
 */
data class LxScriptInfo(
    val id: String,
    val name: String,
    val description: String = "",
    val version: String = "",
    val author: String = "",
    val homepage: String = "",
    val script: String,
    val enabled: Boolean = true,
)

/** 脚本初始化后声明的能力（来自 `lx.send(lx.EVENT_NAMES.inited, ...)`）。 */
data class LxScriptInitInfo(
    val success: Boolean,
    val errorMessage: String? = null,
    /** source -> 支持的 action 列表（musicUrl / lyric / pic） */
    val sources: Map<String, List<String>> = emptyMap(),
    /** source -> 脚本声明的可用音质（flac24bit/flac/320k/128k） */
    val qualities: Map<String, List<String>> = emptyMap(),
) {
    fun supports(source: String, action: String): Boolean =
        sources[source]?.contains(action) == true

    fun qualitiesFor(source: String): Set<String> = qualities[source]?.toSet().orEmpty()
}
