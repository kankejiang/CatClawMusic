package com.catclaw.music.kt.lxmusic

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.catclaw.music.kt.lxmusic.runtime.LxEngine
import com.catclaw.music.kt.lxmusic.runtime.LxHost
import com.catclaw.music.kt.lxmusic.scripts.LxScriptParser
import com.catclaw.music.kt.lxmusic.scripts.LxScriptRuntime
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/**
 * 用户真实音源脚本的加载/取链兼容性验收：
 * 把 `androidTest/assets/lx-scripts/` 下的每个脚本逐个喂给真实的 `LxScriptRuntime`
 * （preload + 沙箱 + 微任务泵 + 真实 OkHttp 宿主），记录加载结果与 `inited` 声明的能力；
 * 再用 kw 搜索出的一首歌真实请求一次直链，验证脚本里的加密/HTTP 链路。
 *
 * 需要网络（kw 搜索 + 脚本自己的 API）。
 */
@RunWith(AndroidJUnit4::class)
class LxScriptFixturesTest {

    private data class Loaded(val name: String, val runtime: LxScriptRuntime)

    private fun context(): Context = ApplicationProvider.getApplicationContext()

    private fun preload(context: Context): String =
        context.assets.open("lx/user-api-preload.js").bufferedReader().use { it.readText() }

    private fun fixtureScripts(context: Context): List<Pair<String, String>> {
        val names = context.assets.list("lx-scripts")?.sorted().orEmpty()
        assertTrue("没有测试脚本 fixture", names.isNotEmpty())
        return names.map { name ->
            name to context.assets.open("lx-scripts/$name").bufferedReader().use { it.readText() }
        }
    }

    @Test
    fun loadAllFixtureScripts() {
        val context = context()
        val preload = preload(context)
        val scripts = fixtureScripts(context)
        println("[lx-fixture] scripts=${scripts.size}")

        var loaded = 0
        for ((name, script) in scripts) {
            // 走真实导入路径：元信息解析（JSDoc @name/@version…）与 App 内导入完全一致
            val info = LxScriptParser.parse(script)
            println(
                "[lx-fixture] $name meta name=${info.name} version=${info.version} " +
                    "author=${info.author} desc=${info.description}",
            )
            val runtime = LxScriptRuntime(info, LxHost(), preload)
            try {
                val startedAt = System.currentTimeMillis()
                val ok = runtime.load()
                val cost = System.currentTimeMillis() - startedAt
                if (ok) {
                    loaded++
                    println(
                        "[lx-fixture] $name OK cost=${cost}ms " +
                            "sources=${runtime.initInfo?.sources} qualities=${runtime.initInfo?.qualities}",
                    )
                } else {
                    println("[lx-fixture] $name FAIL cost=${cost}ms error=${runtime.error}")
                }
            } catch (t: Throwable) {
                println("[lx-fixture] $name CRASH ${t.javaClass.simpleName}: ${t.message}")
            } finally {
                runCatching { runtime.close() }
            }
        }
        println("[lx-fixture] loaded=$loaded/${scripts.size}")
        assertTrue("没有任何真实脚本能加载（preload 兼容性有问题）", loaded > 0)
    }

    /** 真实取链：用加载成功的脚本对 kw 搜索结果请求一次 128k 直链。 */
    @Test
    fun realScriptMusicUrl() {
        val context = context()
        val preload = preload(context)
        val scripts = fixtureScripts(context)
        val engine = LxEngine(LxHost()) {
            context.assets.open("lx/lx-core.js").bufferedReader().use { it.readText() }
        }
        val loaded = ArrayList<Loaded>()
        try {
            engine.load()
            assertTrue("init failed", engine.call("init").ok)
            val search = engine.call("search", """{"source":"kw","name":"周杰伦"}""")
            assertTrue("kw search failed: ${search.error}", search.ok)
            val songmid = Regex("\"songmid\"\\s*:\\s*\"([^\"]+)\"")
                .find(search.valueJson ?: "")?.groupValues?.get(1)
            assertTrue("没有 songmid", songmid != null)
            // kw 脚本只需要 songmid；name/singer 用于个别脚本的兜底匹配
            val musicInfo = """{"source":"kw","songmid":"$songmid","name":"测试","singer":"周杰伦","interval":"04:00"}"""
            println("[lx-real] songmid=$songmid")

            for ((name, script) in scripts) {
                val info = LxScriptParser.parse(script)
                val runtime = LxScriptRuntime(info, LxHost(), preload)
                if (!runtime.load()) {
                    runCatching { runtime.close() }
                    continue
                }
                loaded += Loaded(name, runtime)
            }
            println("[lx-real] loaded=${loaded.size}")

            var success: Pair<String, String>? = null
            for (item in loaded) {
                val url = runCatching { item.runtime.musicUrl("kw", musicInfo, "128k") }
                    .onFailure { println("[lx-real] ${item.name} musicUrl crash: ${it.message}") }
                    .getOrNull()
                println("[lx-real] ${item.name} -> ${url?.take(80)}")
                if (!url.isNullOrBlank() && url.startsWith("http")) {
                    success = item.name to url
                    break
                }
            }
            assertTrue("所有已加载脚本都没取到 kw 直链", success != null)
            println("[lx-real] SUCCESS by ${success!!.first}: ${success.second.take(100)}")
        } finally {
            loaded.forEach { runCatching { it.runtime.close() } }
            engine.close()
        }
    }
}
