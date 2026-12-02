package com.catclaw.music.kt.lxmusic

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.catclaw.music.kt.lxmusic.runtime.LxEngine
import com.catclaw.music.kt.lxmusic.runtime.LxHost
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/**
 * 内置源歌词数据可得性验证（真机）。
 *
 * - kw：用已知有词的 songmid 直接调 `lyric`，验证 §4.10 的 RegExp 修复后能拿到原文（断言）；
 * - wy：Netease eapi 上游对 1.9.4 参数失效，仅打印（不阻断，已记入 handoff §4.10 阻塞项）；
 * - 合并展示由 `LrcParserTest.mergeExtendedStreams` 单测覆盖。
 */
@RunWith(AndroidJUnit4::class)
class LxLyricStreamsTest {

    private val json = kotlinx.serialization.json.Json {
        ignoreUnknownKeys = true
        isLenient = true
    }

    private fun engine(context: Context): LxEngine = LxEngine(LxHost()) {
        context.assets.open("lx/lx-core.js").bufferedReader().use { it.readText() }
    }

    private fun lyricLengths(engine: LxEngine, source: String, infoJson: String): Triple<Int, Int, Int>? {
        val lyric = engine.call("lyric", """{"source":"$source","musicInfo":$infoJson}""")
        if (!lyric.ok) {
            println("[lx-lyric] source=$source FAILED: ${lyric.error}")
            return null
        }
        val obj = json.parseToJsonElement(lyric.valueJson ?: "{}") as? kotlinx.serialization.json.JsonObject
        fun len(key: String): Int =
            (obj?.get(key) as? kotlinx.serialization.json.JsonPrimitive)?.content?.length ?: 0
        return Triple(len("lyric").coerceAtLeast(len("lrc")), len("tlyric").coerceAtLeast(len("tlrc")), len("rlyric").coerceAtLeast(len("rlrc")))
    }

    @Test
    fun kwBuiltinLyricWorks() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val engine = engine(context)
        try {
            engine.load()
            assertTrue("init failed", engine.call("init").ok)
            // 周杰伦《发如雪》——kw 老接口一定带词
            val info = """{"source":"kw","songmid":"118990","name":"发如雪","singer":"周杰伦"}"""
            val lengths = lyricLengths(engine, "kw", info)
            println("[lx-lyric] kw 发如雪 => $lengths")
            assertTrue("kw 内置歌词应当可用（RegExp 修复后）", lengths != null && lengths.first > 0)
        } finally {
            engine.close()
        }
    }

    @Test
    fun wyBuiltinLyricStatusRecorded() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val engine = engine(context)
        try {
            engine.load()
            assertTrue("init failed", engine.call("init").ok)
            // 只记录：上游 eapi 对 1.9.4 参数失效（handoff §4.10），失败不算移植回归
            val info = """{"source":"wy","songmid":"21385957","name":"Lemon","singer":"米津玄師"}"""
            println("[lx-lyric] wy Lemon => ${lyricLengths(engine, "wy", info)}")
        } finally {
            engine.close()
        }
    }
}
