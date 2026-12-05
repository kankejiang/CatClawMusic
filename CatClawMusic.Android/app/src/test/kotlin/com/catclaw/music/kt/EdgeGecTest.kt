package com.catclaw.music.kt

import com.catclaw.music.kt.ui.chat.voice.EdgeGec
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * Sec-MS-GEC v2 对拍：期望值由 edge-tts 7.4.2 的
 * `generate_sec_ms_gec_v2(unix_timestamp)` 生成。
 *
 * 这套算法里 SHA-256 的轮常量被微软改过，CS64 又是另一个混合函数，
 * 只靠“看起来像”不够，必须逐位对拍，否则线上就是 403。
 */
class EdgeGecTest {

    @Test
    fun `matches reference tokens at five minute boundaries`() {
        EdgeGec.clearClockSkew()
        assertEquals(
            "B538F7BBB3CD8361-E46801D7149FAB338E06D8EE425515989069F4E177D2D6E7B0E7B586BD9F1D86",
            EdgeGec.generateSecMsGec(1_765_000_000_000L),
        )
        assertEquals(
            "732D1B44B1009E72-210486F4C51FB6D2D9B68881AC7F31858CB2440C3CF1D7813C49B647E742EE81",
            EdgeGec.generateSecMsGec(1_765_000_300_000L),
        )
        assertEquals(
            "99E54519B490BE5C-E162DB0977FBDCB9B86DD8148BF1BCDC3C0303176CE39852A42B415935C20654",
            EdgeGec.generateSecMsGec(1_800_000_000_000L),
        )
    }

    @Test
    fun `token is stable within a five minute window`() {
        EdgeGec.clearClockSkew()
        val a = EdgeGec.generateSecMsGec(1_765_000_001_000L)
        val b = EdgeGec.generateSecMsGec(1_765_000_199_000L)
        assertEquals(a, b)
    }

    @Test
    fun `custom sha256 matches reference`() {
        val hex = EdgeGec.sha256Digest("hello-world-token".toByteArray()).joinToString("") {
            String.format(java.util.Locale.US, "%02X", it)
        }
        assertEquals("1BF536A8461E7C520D4A11F144E84816540CDAEC3477CF3D288B69D6C17F2FA7", hex)
    }

    @Test
    fun `custom sha256 matches token input`() {
        val data = "1340947350000000006A5AA1D4EAFF4E9FB37E23D68491D6F4".toByteArray()
        val hex = EdgeGec.sha256Digest(data).joinToString("") {
            String.format(java.util.Locale.US, "%02X", it)
        }
        assertEquals("E46801D7149FAB338E06D8EE425515989069F4E177D2D6E7B0E7B586BD9F1D86", hex)
    }

    @Test
    fun `token input matches reference`() {
        assertEquals(
            "1340947350000000006A5AA1D4EAFF4E9FB37E23D68491D6F4",
            EdgeGec.tokenInput(1_765_000_000_000L),
        )
    }
}
