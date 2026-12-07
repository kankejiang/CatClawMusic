package com.catclaw.music.kt.ui.chat.voice

/**
 * 把流式正文切成适合 TTS 的短句。目标是首句尽早播出，而不是等整段回复结束。
 * 不负责去 Markdown；调用方播出前统一走 spokenText()。
 */
internal class VoiceTextChunker(
    private val maxChars: Int = 72,
    private val minSoftCut: Int = 18,
) {
    private val buffer = StringBuilder()

    fun append(delta: String): List<String> {
        if (delta.isEmpty()) return emptyList()
        buffer.append(delta)
        return drain()
    }

    fun flush(): String {
        val rest = buffer.toString().trim()
        buffer.clear()
        return rest
    }

    private fun drain(): List<String> {
        val out = mutableListOf<String>()
        while (buffer.isNotEmpty()) {
            val hard = buffer.indexOfFirst { it in HARD_BOUNDARIES }
            if (hard >= 0) {
                emit(out, hard + 1)
                continue
            }
            if (buffer.length < maxChars) break

            // 没有句末标点时优先在逗号/空格处切，避免把词切成两半。
            var cut = -1
            for (i in minOf(buffer.lastIndex, maxChars - 1) downTo 0) {
                if (buffer[i] in SOFT_BOUNDARIES && i >= minSoftCut) {
                    cut = i + 1
                    break
                }
            }
            if (cut <= 0) cut = maxChars
            emit(out, cut)
        }
        return out
    }

    private fun emit(out: MutableList<String>, end: Int) {
        val text = buffer.substring(0, end).trim()
        buffer.delete(0, end)
        if (text.isNotEmpty()) out += text
    }

    private companion object {
        val HARD_BOUNDARIES = charArrayOf('。', '！', '？', '!', '?', '；', ';', '\n')
        val SOFT_BOUNDARIES = charArrayOf('，', ',', '、', ' ')
    }
}
