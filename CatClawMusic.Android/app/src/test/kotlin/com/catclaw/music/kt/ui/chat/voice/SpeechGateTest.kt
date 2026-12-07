package com.catclaw.music.kt.ui.chat.voice

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class SpeechGateTest {

    private fun gate(pause: TurnPause = TurnPause.QUICK) = SpeechGate(echoCancelled = true, pause = pause)

    @Test
    fun speechStartsAfterConsecutiveLoudFramesAndEndsAfterHangover() {
        val gate = gate(TurnPause.QUICK)
        var now = 0L
        repeat(5) {
            now += 20
            assertEquals(SpeechGate.Edge.NONE, gate.consume(-20.0, now))
        }
        assertEquals(SpeechGate.Edge.START, gate.consume(-20.0, now + 20))
        now += 20
        // 700ms hangover at QUICK
        repeat(34) {
            now += 20
            assertEquals(SpeechGate.Edge.NONE, gate.consume(-80.0, now))
        }
        assertEquals(SpeechGate.Edge.END, gate.consume(-80.0, now + 20))
    }

    @Test
    fun levelOfSilenceAndTone() {
        assertEquals(-100.0, SpeechGate.levelOf(ShortArray(10), 10), 0.01)
        val tone = ShortArray(320) { if (it % 2 == 0) 10_000 else -10_000 }
        val db = SpeechGate.levelOf(tone, tone.size)
        assertTrue(db > -20.0)
    }
}
