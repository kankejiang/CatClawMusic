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
        assertTrue(overlay.contains("RemoteImages.fetchBytes"))
        assertTrue(overlay.contains("normalizeCoverUrl"))
        assertTrue(overlay.contains("ImageView"))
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
    @Test
    fun `耳机场景自动走内录并保留麦克风回退`() {
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/SongRecognitionOverlay.kt")
        val service = source("app/src/main/kotlin/com/catclaw/music/kt/ui/songid/InternalAudioCaptureService.kt")
        val manifest = source("app/src/main/AndroidManifest.xml")
        assertTrue(overlay.contains("shouldUseInternalAudio"))
        assertTrue(overlay.contains("InternalAudioCapture.capture"))
        assertTrue(overlay.contains("startMicrophone()"))
        assertFalse(overlay.contains("DEBUG_TEST_INTERNAL"))
        assertTrue(service.contains("AudioPlaybackCaptureConfiguration"))
        assertTrue(manifest.contains("foregroundServiceType=\"mediaProjection\""))
        assertTrue(manifest.contains("FOREGROUND_SERVICE_MEDIA_PROJECTION"))
    }

    @Test
    fun `识曲结果可以播放和搜索兜底`() {
        val bridge = source("app/src/main/kotlin/com/catclaw/music/kt/service/RecognitionPlayback.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/SongRecognitionOverlay.kt")
        assertTrue(bridge.contains("NeteasePlayUrlResolver"))
        assertTrue(bridge.contains("playbackSession.ensure()"))
        assertTrue(bridge.contains("controller.playSongs"))
        assertTrue(bridge.contains("api.searchSongs"))
        assertTrue(overlay.contains("playCurrent()"))
        assertTrue(overlay.contains("searchVersions("))
        assertTrue(overlay.contains("playOnline("))
    }

    @Test
    fun `结果卡有历史收藏分享和打开网易云`() {
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/SongRecognitionOverlay.kt")
        val history = source("app/src/main/kotlin/com/catclaw/music/kt/service/RecognitionHistory.kt")
        val bridge = source("app/src/main/kotlin/com/catclaw/music/kt/service/RecognitionPlayback.kt")
        assertTrue(overlay.contains("showHistory()"))
        assertTrue(overlay.contains("toggleFavorite()"))
        assertTrue(overlay.contains("Intent.ACTION_SEND"))
        assertTrue(overlay.contains("music.163.com/song?id="))
        assertTrue(history.contains("SharedPreferences") || history.contains("getSharedPreferences"))
        assertTrue(bridge.contains("toggleFavorite"))
    }

}
