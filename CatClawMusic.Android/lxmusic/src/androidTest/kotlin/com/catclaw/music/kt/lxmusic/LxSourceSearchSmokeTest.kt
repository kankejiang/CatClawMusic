package com.catclaw.music.kt.lxmusic

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.catclaw.music.kt.lxmusic.runtime.LxEngine
import com.catclaw.music.kt.lxmusic.runtime.LxHost
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** 五源搜索可用性冒烟（tx/mg 上游状态记录用）。 */
@RunWith(AndroidJUnit4::class)
class LxSourceSearchSmokeTest {

    @Test
    fun searchAllSources() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val engine = LxEngine(LxHost()) {
            context.assets.open("lx/lx-core.js").bufferedReader().use { it.readText() }
        }
        try {
            engine.load()
            assertTrue("init failed", engine.call("init").ok)
            var hit = 0
            for (source in listOf("kw", "kg", "tx", "wy", "mg")) {
                val result = runCatching { engine.call("search", """{"source":"$source","name":"jay"}""") }
                    .getOrNull()
                val value = result?.valueJson ?: ""
                val count = Regex("\"songmid\"").findAll(value).count()
                println("[lx-src] $source ok=${result?.ok} error=${result?.error} songs=$count bytes=${value.length}")
                if (count > 0) hit++
            }
            println("[lx-src] sourcesWithResults=$hit/5")
        } finally {
            engine.close()
        }
    }
}
