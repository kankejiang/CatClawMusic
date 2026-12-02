package com.catclaw.music.kt.lxmusic

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/**
 * [LxQuality] 的纯 JVM 单测：音质解析、候选降级、徽标。
 *
 * 这些规则直接决定「设置了 320k 但源只有 128k」时会不会取链失败，
 * 以及列表上要不要显示无损徽标，改的时候别把它们弄丢。
 */
class LxQualityTest {

    @Test
    fun `解析源返回的 types 数组`() {
        val json = """[{"type":"flac","size":"25.0M"},{"type":"320k","size":"8.0M"},{"type":"128k","size":"3.2M"}]"""
        assertEquals(listOf("flac", "320k", "128k"), LxQuality.parseTypes(json))
    }

    @Test
    fun `types 非法时返回空表而不是抛异常`() {
        assertEquals(emptyList<String>(), LxQuality.parseTypes("not-json"))
        assertEquals(emptyList<String>(), LxQuality.parseTypes(null))
        assertEquals(emptyList<String>(), LxQuality.parseTypes(""))
    }

    @Test
    fun `设置品质可用时优先，然后向下降级`() {
        val candidates = LxQuality.chooseCandidates(
            preferred = "320k",
            available = listOf("flac", "320k", "128k"),
            scriptQualitys = emptySet(),
        )
        assertEquals(listOf("320k", "128k"), candidates)
    }

    @Test
    fun `设置品质不可用时从更高品质向低取`() {
        val candidates = LxQuality.chooseCandidates(
            preferred = "flac",
            available = listOf("320k", "128k"),
            scriptQualitys = emptySet(),
        )
        assertEquals(listOf("320k", "128k"), candidates)
    }

    @Test
    fun `脚本声明参与取交集`() {
        val candidates = LxQuality.chooseCandidates(
            preferred = "320k",
            available = listOf("flac", "320k", "128k"),
            scriptQualitys = setOf("320k", "128k"),
        )
        // 歌曲有 flac 但脚本不支持，候选里不应出现
        assertEquals(listOf("320k", "128k"), candidates)
    }

    @Test
    fun `歌曲没有 types 但脚本声明了品质时按脚本降级`() {
        val candidates = LxQuality.chooseCandidates(
            preferred = "flac",
            available = emptyList(),
            scriptQualitys = setOf("flac", "320k", "128k"),
        )
        assertEquals(listOf("flac", "320k", "128k"), candidates)
    }

    @Test
    fun `设置比所有可用都低时退到可用里最高的`() {
        val candidates = LxQuality.chooseCandidates(
            preferred = "128k",
            available = listOf("320k"),
            scriptQualitys = emptySet(),
        )
        assertEquals(listOf("320k"), candidates)
    }

    @Test
    fun `全空时仍给一个兜底候选`() {
        val candidates = LxQuality.chooseCandidates("320k", emptyList(), emptySet())
        assertEquals(listOf("320k", "128k"), candidates)
    }

    @Test
    fun `无损徽标优先级 24bit 高于 flac 高于 320k`() {
        assertEquals(LxQuality.FLAC24BIT, LxQuality.badgeQuality(listOf("flac24bit", "flac", "320k")))
        assertEquals(LxQuality.FLAC, LxQuality.badgeQuality(listOf("flac", "320k")))
        assertEquals(LxQuality.K320, LxQuality.badgeQuality(listOf("320k", "128k")))
        assertNull(LxQuality.badgeQuality(listOf("128k")))
        assertNull(LxQuality.badgeQuality(emptyList()))
    }

    @Test
    fun `LxSong 从 rawJson 里解析出可用音质`() {
        val json = Json { ignoreUnknownKeys = true }
        val obj = json.parseToJsonElement(
            """{"songmid":"123","name":"歌","singer":"人","interval":"03:20",
                "types":[{"type":"flac","size":"25M"},{"type":"320k","size":"8M"}]}""",
        ).jsonObject
        val song = LxSong.fromJson("kw", obj)!!
        assertEquals(listOf("flac", "320k"), song.qualities)
    }
}
