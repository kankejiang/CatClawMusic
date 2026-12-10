package com.catclaw.music.kt.ui

import java.io.File
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SongRecognitionTest {
    @Test
    fun `圆环菜单用识曲替换歌词`() {
        val menu = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingVoiceRadialMenu.kt")
        assertTrue(menu.contains("RECOGNIZE(\"识曲\""))
        assertFalse(menu.contains("LYRICS(\"歌词\""))
        assertTrue(menu.contains("RadialAction.RECOGNIZE"))
    }

    @Test
    fun `识曲走 AFP 指纹和网易云 audio match`() {
        val matcher = source("app/src/main/kotlin/com/catclaw/music/kt/ui/songid/NeteaseAudioMatcher.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/SongRecognitionOverlay.kt")
        assertTrue(matcher.contains("https://interface.music.163.com/api/music/audio/match"))
        assertTrue(matcher.contains("rawdata"))
        assertTrue(matcher.contains("shazam_v2"))
        assertTrue(overlay.contains("AudioRecord("))
        assertTrue(overlay.contains("AfpEncoder(") && overlay.contains("matcher.match("))
    }

    @Test
    fun `AFP 资源随 APK 打包`() {
        assertTrue(File("src/main/assets/afp/afp.html").isFile)
        assertTrue(File("src/main/assets/afp/afp.js").isFile)
        assertTrue(File("src/main/assets/afp/afp.wasm").isFile)
    }

    private val root: File by lazy {
        var dir: File? = File(".").absoluteFile
        while (dir != null && !File(dir, "app/src/main/kotlin").isDirectory) dir = dir.parentFile
        require(dir != null) { "从 ${File(".").absolutePath} 往上找不到仓库根" }
        dir
    }

    private fun source(path: String): String = File(root, path).readText()
}
