package com.catclaw.music.kt.ui.chat

import com.catclaw.music.kt.ui.chat.voice.VoiceModelManager
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 语音模型清单的纯逻辑门禁（不联网、不依赖 Android Context）：
 * 下载进度 / 完成判定都按 `expectedBytes` 校验，写错一个数字会让「下载完成」永远不成立。
 */
class VoiceModelFilesTest {

    @Test
    fun `模型文件清单完整且大小为正`() {
        val files = VoiceModelManager.FILES
        assertEquals("sherpa streaming zipformer 需要 3 个 onnx + tokens", 4, files.size)
        assertTrue(files.all { it.expectedBytes > 0 })
        assertTrue(
            "文件名要和 sherpa 双语模型目录一致",
            files.map { it.name }.containsAll(
                listOf(
                    "encoder-epoch-99-avg-1.int8.onnx",
                    "decoder-epoch-99-avg-1.int8.onnx",
                    "joiner-epoch-99-avg-1.int8.onnx",
                    "tokens.txt",
                ),
            ),
        )
        assertEquals(
            "总大小变了要同步更新文案里的约 200MB",
            198_270_793L,
            VoiceModelManager.TOTAL_BYTES,
        )
    }

    @Test
    fun `下载地址走可访问的镜像`() {
        assertTrue(VoiceModelManager.MODEL_BASE.startsWith("https://hf-mirror.com/"))
        assertTrue(VoiceModelManager.MODEL_BASE.endsWith("/"))
    }
}
