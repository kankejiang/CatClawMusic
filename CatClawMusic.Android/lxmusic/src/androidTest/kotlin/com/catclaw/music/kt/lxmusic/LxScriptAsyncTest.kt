package com.catclaw.music.kt.lxmusic

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.catclaw.music.kt.lxmusic.runtime.LxHostApi
import com.catclaw.music.kt.lxmusic.scripts.LxScriptParser
import com.catclaw.music.kt.lxmusic.scripts.LxScriptRuntime
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/**
 * P3 验收：用户脚本里的 `async/await` 能被宿主正确推进。
 *
 * 这条用例刻意不用网络：脚本只 `await null`（生成微任务）再返回直链。
 * 如果引擎不泵 QuickJS 的任务队列，`.then` 续体永远不会执行，
 * `musicUrl` 会拿到 null —— 这正是 app.cash.quickjs 0.9.2 的坑。
 *
 * 需要真机/模拟器：`.\gradlew.bat :lxmusic:connectedAndroidTest`
 */
@RunWith(AndroidJUnit4::class)
class LxScriptAsyncTest {

    private class NoopHost : LxHostApi {
        override fun httpRequest(reqJson: String) = """{"error":"network disabled in test"}"""
        override fun md5(text: String) = ""
        override fun aesEncrypt(text: String, key: String, iv: String, mode: String) = ""
        override fun aesDecrypt(text: String, key: String, iv: String, mode: String) = ""
        override fun base64EncodeUtf8(text: String) = ""
        override fun base64DecodeUtf8(base64: String) = ""
        override fun base64EncodeBytes(bytesJson: String) = ""
        override fun base64DecodeBytes(base64: String) = "[]"
        override fun log(level: String, tag: String, message: String) {}
        override fun nowMs(): Double = System.currentTimeMillis().toDouble()
        override fun appVersion() = "test"
    }

    @Test
    fun asyncAwaitScriptReturnsUrl() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val preload = context.assets.open("lx/user-api-preload.js").bufferedReader().use { it.readText() }
        val script = """
            globalThis.lx.on('request', async ({ source, action, info }) => {
              await null
              await null
              return 'https://example.com/audio.mp3'
            })
            globalThis.lx.send('inited', {
              status: true,
              sources: { kw: { name: 'kw', type: 'music', actions: ['musicUrl'], qualitys: ['128k'] } }
            })
        """.trimIndent()

        val runtime = LxScriptRuntime(LxScriptParser.parse(script), NoopHost(), preload)
        try {
            assertTrue("script load failed: ${runtime.error}", runtime.load())
            assertTrue("init 没有声明 kw/musicUrl", runtime.initInfo?.supports("kw", "musicUrl") == true)
            assertEquals("https://example.com/audio.mp3", runtime.musicUrl("kw", "{}", "128k"))
        } finally {
            runtime.close()
        }
    }
}
