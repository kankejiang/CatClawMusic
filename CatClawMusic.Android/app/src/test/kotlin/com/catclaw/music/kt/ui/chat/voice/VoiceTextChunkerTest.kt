package com.catclaw.music.kt.ui.chat.voice

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class VoiceTextChunkerTest {

    @Test
    fun sentenceIsEmittedBeforeTheFullReplyEnds() {
        val chunker = VoiceTextChunker()
        assertTrue(chunker.append("你好呀").isEmpty())
        assertEquals(listOf("你好呀。"), chunker.append("。接下来我"))
        assertEquals("接下来我", chunker.flush())
    }

    @Test
    fun longTextWithoutPunctuationIsSplitAtSoftBoundaryOrLimit() {
        val chunker = VoiceTextChunker(maxChars = 20)
        val first = chunker.append("这是一段没有句号但是有逗号的很长很长的语音回复内容，继续")
        assertTrue(first.isNotEmpty())
        assertTrue(first.all { it.length <= 22 })
        assertTrue(chunker.flush().length <= 22)
    }
}
