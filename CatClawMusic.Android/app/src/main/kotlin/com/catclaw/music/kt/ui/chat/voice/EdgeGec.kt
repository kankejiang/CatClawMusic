package com.catclaw.music.kt.ui.chat.voice

/**
 * 微软 Edge「大声朗读」的 Sec-MS-GEC v2 令牌。
 *
 * Edge TTS 是免费的在线语音服务，但 2026 年起握手要求 v2 令牌：
 * `<16 位 CS64>-<64 位微软变体 SHA256>`。CS64 和变体 SHA256 都不能用
 * 标准 MessageDigest 代替；这里按公开协议独立实现，并用参考实现的对拍值做单测。
 *
 * 纯 JVM 代码，不依赖 Android，方便在单元测试里验证。
 */
internal object EdgeGec {

    private const val TRUSTED_CLIENT_TOKEN = "6A5AA1D4EAFF4E9FB37E23D68491D6F4"
    private const val WIN_EPOCH = 11_644_473_600L
    private const val M = 0xFFFFFFFFL

    @Volatile
    private var clockSkewSeconds = 0.0

    fun adjustClockSkew(seconds: Double) {
        clockSkewSeconds += seconds
    }

    fun clearClockSkew() {
        clockSkewSeconds = 0.0
    }

    internal fun tokenInput(unixMillis: Long): String {
        val unix = unixMillis / 1000.0 + clockSkewSeconds
        var ticks = unix + WIN_EPOCH
        ticks -= ticks % 300.0
        return String.format(java.util.Locale.US, "%.0f", ticks * 10_000_000.0) +
            TRUSTED_CLIENT_TOKEN
    }

    /** 用给定 Unix 毫秒生成 v2 令牌；测试可传固定值。 */
    fun generateSecMsGec(unixMillis: Long): String {
        val strToHash = tokenInput(unixMillis)
        val data = strToHash.toByteArray(Charsets.US_ASCII)
        val digest = sha256Digest(data)
        val cs64 = cs64Hex(cs64Digest(data, digest))
        return "$cs64-${hexUpper(digest)}"
    }

    // ------------------------------------------------------------------ SHA-256

    private val SHA256_INITIAL = longArrayOf(
        0x6A09E667L, 0xBB67AE85L, 0x3C6EF372L, 0xA54FF53AL,
        0x510E527FL, 0x9B05688CL, 0x1F83D9ABL, 0x5BE0CD19L,
    )

    private val SHA256_STATE = longArrayOf(
        0xFD9FBEA2L, 0x91243CE7L, 0xBE499094L, 0xCD2E1E0AL,
        0x6C006F49L, 0x04BD35ABL, 0xFEB0A7E4L, 0x03EFFBD2L,
    )

    private val SHA256_SCHEDULE = longArrayOf(
        0xEB24BF9EL, 0x1558691FL, 0xA0C09EE2L, 0x0CFA32BAL,
        0xA622EE8CL, 0xD1DD9491L, 0xC0DD25A0L, 0xF9E70AB6L,
        0xF0C31573L, 0x7058CE4EL, 0x7188E606L, 0x00E5AB33L,
        0xD258B060L, 0x72766564L,
    )

    private val K = longArrayOf(
        0x428A2F98L, 0x71374491L, 0xB5C0FBCFL, 0xE9B5DBA5L,
        0x3956C25BL, 0x59F111F1L, 0x923F82A4L, 0xAB1C5ED5L,
        0xD807AA98L, 0x12835B01L, 0x243185BEL, 0x550C7DC3L,
        0x72BE5D74L, 0x80DEB1FEL, 0x9BDC06A7L, 0xC19BF174L,
        0xE49B69C1L, 0xEFBE4786L, 0x0FC19DC6L, 0x240CA1CCL,
        0x2DE92C6FL, 0x4A7484AAL, 0x5CB0A9DCL, 0x76F988DAL,
        0x983E5152L, 0xA831C66DL, 0xB00327C8L, 0xBF597FC7L,
        0xC6E00BF3L, 0xD5A79147L, 0x06CA6351L, 0x14292967L,
        0x27B70A85L, 0x2E1B2138L, 0x4D2C6DFCL, 0x53380D13L,
        0x650A7354L, 0x766A0ABBL, 0x81C2C92EL, 0x92722C85L,
        0xA2BFE8A1L, 0xA81A664BL, 0xC24B8B70L, 0xC76C51A3L,
        0xD192E819L, 0xD6990624L, 0xF40E3585L, 0x106AA070L,
        0x19A4C116L, 0x1E376C08L, 0x2748774CL, 0x34B0BCB5L,
        0x391C0CB3L, 0x4ED8AA4AL, 0x5B9CCA4FL, 0x682E6FF3L,
        0x748F82EEL, 0x78A5636FL, 0x84C87814L, 0x8CC70208L,
        0x90BEFFFAL, 0xA4506CEBL, 0xBEF9A3F7L, 0xC67178F2L,
    )

    private const val SHA256_ADJUSTMENT = 0xC9DC06A7L
    private const val SIGMA0_ADJUSTMENT = 0x059C0B80L
    private const val SIGMA1_ADJUSTMENT = 0x000B92C0L

    private fun rol16(v: Long): Long {
        val x = v and M
        return ((x shl 16) or (x ushr 16)) and M
    }

    private fun rotr(v: Long, n: Int): Long {
        val x = v and M
        return ((x ushr n) or (x shl (32 - n))) and M
    }

    private fun sigma0(v: Long): Long =
        ((v ushr 7) xor (v shl 25) xor (v ushr 18) xor (v shl 14) xor (v ushr 3)) and M

    private fun sigma1(v: Long): Long =
        ((v ushr 17) xor (v shl 15) xor (v ushr 19) xor (v shl 13) xor (v ushr 10)) and M

    private fun sha256Rounds(state: LongArray, words: LongArray, firstRound: Int): LongArray {
        var a = state[0]
        var b = state[1]
        var c = state[2]
        var d = state[3]
        var e = state[4]
        var f = state[5]
        var g = state[6]
        var h = state[7]
        for (i in firstRound until 64) {
            val kk = if (firstRound == 14 && i == 14) SHA256_ADJUSTMENT else K[i]
            val s1 = rotr(e, 6) xor rotr(e, 11) xor rotr(e, 25)
            val ch = g xor (e and (f xor g))
            val t1 = (h + s1 + ch + kk + words[i]) and M
            val s0 = rotr(a, 2) xor rotr(a, 13) xor rotr(a, 22)
            val maj = (a and b) or (c and (a or b))
            val t2 = (s0 + maj) and M
            h = g
            g = f
            f = e
            e = (d + t1) and M
            d = c
            c = b
            b = a
            a = (t1 + t2) and M
        }
        return longArrayOf(a, b, c, d, e, f, g, h)
    }

    private fun expandSchedule(words: LongArray, firstWord: Int) {
        for (i in firstWord until 64) {
            val x = words[i - 2]
            val y = words[i - 15]
            val s1 = (x ushr 17) xor (x shl 15) xor (x ushr 19) xor (x shl 13) xor (x ushr 10)
            val s0 = (y ushr 7) xor (y shl 25) xor (y ushr 18) xor (y shl 14) xor (y ushr 3)
            words[i] = (s1 + words[i - 7] + s0 + words[i - 16]) and M
        }
    }

    private fun sha256Init(data: ByteArray): LongArray {
        val words = LongArray(64)
        words[14] = ((data[0].toLong() and 0xff) shl 16) or
            ((data[1].toLong() and 0xff) shl 8) or (data[2].toLong() and 0xff)
        words[15] = ((data[3].toLong() and 0xff) shl 24) or
            ((data[4].toLong() and 0xff) shl 16) or
            ((data[5].toLong() and 0xff) shl 8) or (data[6].toLong() and 0xff)
        for (index in 16 until 30) {
            var value = SHA256_SCHEDULE[index - 16]
            if (index - 2 >= 14) {
                var s1 = sigma1(words[index - 2])
                if (index == 16) s1 = s1 xor SIGMA1_ADJUSTMENT
                value += s1
            }
            if (index - 7 >= 14) value += words[index - 7]
            if (index - 15 >= 14) {
                var s0 = sigma0(words[index - 15])
                if (index == 29) s0 = s0 xor SIGMA0_ADJUSTMENT
                value += s0
            }
            words[index] = value and M
        }
        words[30] = (sigma1(words[28]) + words[23] + sigma0(words[15]) + words[14] +
            SHA256_ADJUSTMENT - K[14]) and M
        expandSchedule(words, 31)
        val working = sha256Rounds(SHA256_STATE, words, 14)
        val out = LongArray(8)
        for (i in 0 until 8) out[i] = (SHA256_INITIAL[i] + working[i]) and M
        return out
    }

    /** 微软变体 SHA-256；与标准 SHA-256 结果不同，不要换成 MessageDigest。 */
    fun sha256Digest(data: ByteArray): ByteArray {
        require(data.size >= 7) { "need >= 7 bytes" }
        val length = 57L + data.size
        val zeroPad = (((55 - length) % 64 + 64) % 64).toInt()
        val padded = ByteArray(data.size - 7 + 1 + zeroPad + 8)
        var p = 0
        System.arraycopy(data, 7, padded, p, data.size - 7)
        p += data.size - 7
        padded[p++] = 0x80.toByte()
        p += zeroPad
        var bits = length * 8
        for (i in 7 downTo 0) {
            padded[p + i] = (bits and 0xff).toByte()
            bits = bits ushr 8
        }
        val state = sha256Init(data.copyOf(7))
        var off = 0
        while (off < padded.size) {
            val words = LongArray(64)
            for (i in 0 until 16) {
                words[i] = ((padded[off + i * 4].toLong() and 0xff) shl 24) or
                    ((padded[off + i * 4 + 1].toLong() and 0xff) shl 16) or
                    ((padded[off + i * 4 + 2].toLong() and 0xff) shl 8) or
                    (padded[off + i * 4 + 3].toLong() and 0xff)
            }
            expandSchedule(words, 16)
            val working = sha256Rounds(state, words, 0)
            for (i in 0 until 8) state[i] = (state[i] + working[i]) and M
            off += 64
        }
        val out = ByteArray(32)
        for (i in 0 until 8) {
            out[i * 4] = (state[i] ushr 24).toByte()
            out[i * 4 + 1] = (state[i] ushr 16).toByte()
            out[i * 4 + 2] = (state[i] ushr 8).toByte()
            out[i * 4 + 3] = state[i].toByte()
        }
        return out
    }

    // --------------------------------------------------------------------- CS64

    private val CS64_COEFFICIENTS = arrayOf(
        longArrayOf(0xE82E91B1L, 0xB32700D0L), longArrayOf(0x44DE24C6L, 0x88DFF51DL),
        longArrayOf(0x3BEB65BCL, 0x29514038L), longArrayOf(0xC89C5933L, 0xB328CBDFL),
        longArrayOf(0x8D1EC211L, 0xD405B4D5L), longArrayOf(0x314EF5D5L, 0x26E55F3CL),
        longArrayOf(0xE92491B1L, 0x607801C6L), longArrayOf(0xF0A5B9D5L, 0x82B2C1FBL),
        longArrayOf(0x06064CF3L, 0xFA51A3DAL), longArrayOf(0xDA79FA60L, 0x207CC464L),
        longArrayOf(0xBED20560L, 0x3C3C74F3L), longArrayOf(0x89F9C9F8L, 0xD2D14B61L),
        longArrayOf(0x35FA38C6L, 0xBB04A2C1L), longArrayOf(0xCB49E3C6L, 0xC5626167L),
    )
    private const val CS64_FACTOR = 0x82893933L
    private const val CS64_ADJUSTMENT0 = 0xF2F90B1AL
    private const val CS64_ADJUSTMENT1 = 0x0B1A0000L

    private fun wordsLe4Even(data: ByteArray): LongArray {
        val pad = (4 - data.size % 4) % 4
        val d = ByteArray(data.size + pad)
        System.arraycopy(data, 0, d, 0, data.size)
        var n = d.size / 4
        if (n % 2 == 1) n += 1
        val out = LongArray(n)
        for (i in 0 until d.size / 4) {
            out[i] = (d[i * 4].toLong() and 0xff) or
                ((d[i * 4 + 1].toLong() and 0xff) shl 8) or
                ((d[i * 4 + 2].toLong() and 0xff) shl 16) or
                ((d[i * 4 + 3].toLong() and 0xff) shl 24)
        }
        return out
    }

    private fun cs64Digest(data: ByteArray, digest: ByteArray): LongArray {
        var keyA = (digest[0].toLong() and 0xff) or
            ((digest[1].toLong() and 0xff) shl 8) or
            ((digest[2].toLong() and 0xff) shl 16) or
            ((digest[3].toLong() and 0xff) shl 24)
        var keyB = (digest[4].toLong() and 0xff) or
            ((digest[5].toLong() and 0xff) shl 8) or
            ((digest[6].toLong() and 0xff) shl 16) or
            ((digest[7].toLong() and 0xff) shl 24)
        keyA = keyA or 1
        keyB = keyB or 1
        val f0 = (keyA * CS64_FACTOR) and M
        val f1 = (keyB * CS64_FACTOR) and M

        val terms = ArrayList<Long>()
        val offsets = ArrayList<Long>()
        for (i in CS64_COEFFICIENTS.indices) {
            terms.add((CS64_COEFFICIENTS[i][0] * (if (i % 2 == 0) f0 else f1)) and M)
            offsets.add(CS64_COEFFICIENTS[i][1])
        }

        val prefixed = ByteArray(data.size + 1)
        System.arraycopy(data, 0, prefixed, 1, data.size)
        val ws = wordsLe4Even(prefixed)
        for (index in ws.indices) {
            val word = ws[index]
            val even = index % 2 == 0
            var term = word * (if (even) keyA else keyB)
            var offset = rol16(word) * (if (even) 0xEF0569FBL else 0xC31713DBL)
            if (index == 0) {
                term += CS64_ADJUSTMENT0 * f0
                offset += CS64_ADJUSTMENT1
            }
            terms.add(term and M)
            offsets.add(offset and M)
        }

        var swapAcc = 0L
        var swapLast = 0L
        var state = 0L
        var acc = 0L
        var index = 0
        while (index + 1 < terms.size) {
            val x = terms[index]
            val y = terms[index + 1]
            var t = rol16((offsets[index] + x) and M)
            var q = (t * 0x76F50F34L) and M
            swapAcc = (swapAcc + ((rol16(q) * 0xC3EFEA97L + q) and M)) and M
            t = rol16((offsets[index + 1] + y) and M)
            q = (t * 0x1881CE3CL) and M
            swapLast = (rol16(q) * 0x35BD1EC9L + q) and M
            swapAcc = (swapAcc + swapLast) and M

            state = (state * keyA + x) and M
            state = (rol16(state) * 0xCF98B111L) and M
            state = (rol16(state) * 0x87085B9FL) and M
            state = (rol16(state) * 0x12CEB96DL) and M
            state = (rol16(state) * 0x257E1D83L) and M
            acc = (acc + state) and M
            var t2 = (state * keyB + y) and M
            t2 = (rol16(t2) * 0xA27416F5L) and M
            t2 = (rol16(t2) * 0xD38396FFL) and M
            state = (rol16((rol16(t2) * 0x7C932B89L) and M) * 0xBFA49F69L) and M
            acc = (acc + state) and M
            index += 2
        }
        return longArrayOf(swapLast xor state, swapAcc xor acc)
    }

    private fun hexUpper(b: ByteArray): String {
        val sb = StringBuilder(b.size * 2)
        for (x in b) sb.append(String.format(java.util.Locale.US, "%02X", x))
        return sb.toString()
    }

    private fun cs64Hex(pair: LongArray): String {
        val sb = StringBuilder(16)
        for (w in pair) {
            sb.append(String.format(java.util.Locale.US, "%02X", w and 0xff))
            sb.append(String.format(java.util.Locale.US, "%02X", (w ushr 8) and 0xff))
            sb.append(String.format(java.util.Locale.US, "%02X", (w ushr 16) and 0xff))
            sb.append(String.format(java.util.Locale.US, "%02X", (w ushr 24) and 0xff))
        }
        return sb.toString()
    }
}
