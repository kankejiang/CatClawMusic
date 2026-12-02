package com.catclaw.music.kt.lxmusic

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull

/**
 * LX 音质工具：解析源返回的 `types`、按「设置品质 → 歌曲可用 → 脚本声明」挑候选品质、给列表徽标。
 *
 * lx 的语义见 `lx-music-mobile/src/core/music/utils.ts` 的 `getPlayQuality`：
 * 设置里选的是**上限**，歌曲没有该品质时向下降级（320k → 128k），
 * 同时还要和用户音源脚本声明的 `qualitys` 取交集，否则脚本直接报「不支持该音质」。
 *
 * 纯 JVM 逻辑（不碰 Android），单测见 `LxQualityTest`。
 */
object LxQuality {

    const val FLAC24BIT = "flac24bit"
    const val FLAC = "flac"
    const val K320 = "320k"
    const val K128 = "128k"

    /** 从高到低。索引越小品质越高。 */
    val ORDER: List<String> = listOf(FLAC24BIT, FLAC, K320, K128)

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    /** `types` 形如 `[{"type":"320k","size":"8.0M"}, ...]`；兼容裸字符串数组。 */
    fun parseTypes(typesJson: String?): List<String> {
        if (typesJson.isNullOrBlank()) return emptyList()
        return runCatching {
            val array = json.parseToJsonElement(typesJson) as? JsonArray ?: return emptyList()
            array.mapNotNull { element ->
                when (element) {
                    is JsonObject -> (element["type"] as? JsonPrimitive)?.contentOrNull
                    is JsonPrimitive -> element.contentOrNull
                    else -> null
                }
            }.map { it.trim() }.filter { it.isNotEmpty() }.distinct()
        }.getOrDefault(emptyList())
    }

    fun rank(quality: String): Int = ORDER.indexOf(quality).let { if (it >= 0) it else ORDER.size }

    fun isLossless(quality: String): Boolean = quality == FLAC || quality == FLAC24BIT

    /**
     * 候选品质，按尝试顺序排列（第一个是最想要的）。
     *
     * 规则：
     * 1. 可用池 = 歌曲 `types` 与脚本 `qualitys` 的交集（任一方为空则不限制）；
     * 2. 从设置品质开始向**低**取（320k 不可用就试 128k），与 lx 一致；
     * 3. 设置品质比池里所有品质都低 / 池为空时，退到池里最高的那个，保证能出链接；
     * 4. 最后总会带一个兜底品质让错误暴露在真实取链处，而不是空列表直接失败。
     */
    fun chooseCandidates(
        preferred: String,
        available: List<String>,
        scriptQualitys: Set<String>,
    ): List<String> {
        val usable = available.filter { it in ORDER }.distinct()
        val declared = scriptQualitys.filter { it in ORDER }.distinct()
        val pool = when {
            usable.isNotEmpty() && declared.isNotEmpty() -> usable.filter { it in declared }
                .ifEmpty { usable.filter { it in ORDER } }
            usable.isNotEmpty() -> usable
            declared.isNotEmpty() -> ORDER.filter { it in declared }
            else -> ORDER
        }.sortedBy { rank(it) }

        if (pool.isEmpty()) return listOf(preferred)

        val preferredRank = rank(preferred).let { if (it >= ORDER.size) ORDER.size - 1 else it }
        // 从设置品质向低：rank 越大品质越低
        val downwards = pool.filter { rank(it) >= preferredRank }
        if (downwards.isNotEmpty()) return downwards

        // 设置品质比池里所有品质都低：退到池里最高
        return pool.take(1)
    }

    /** 列表徽标应展示的品质（取最高可用；没有 flac/320k 时不展示）。 */
    fun badgeQuality(qualities: List<String>): String? = when {
        qualities.contains(FLAC24BIT) -> FLAC24BIT
        qualities.contains(FLAC) -> FLAC
        qualities.contains(K320) -> K320
        else -> null
    }

    /** 诊断/日志用：`[flac,320k]`。 */
    fun displayName(quality: String): String = when (quality) {
        FLAC24BIT -> "24bit"
        FLAC -> "FLAC"
        K320 -> "320k"
        K128 -> "128k"
        else -> quality
    }
}
