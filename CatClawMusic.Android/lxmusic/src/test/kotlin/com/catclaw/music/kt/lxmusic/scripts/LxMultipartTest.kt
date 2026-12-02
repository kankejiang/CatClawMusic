package com.catclaw.music.kt.lxmusic.scripts

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** `lx.request({ formData })` 的 multipart 编码。 */
class LxMultipartTest {

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    @Test
    fun `普通字段编码成 text 部分`() {
        val form = json.parseToJsonElement("""{"a":"1","b":"你好"}""").jsonObject
        val body = LxMultipart.build(form, boundary = "BOUND")
        val text = body.bytes.toString(Charsets.UTF_8)
        assertTrue(text.startsWith("--BOUND\r\n"))
        assertTrue(text.contains("name=\"a\""))
        assertTrue(text.contains("\r\n\r\n1\r\n"))
        assertTrue(text.contains("name=\"b\""))
        assertTrue(text.contains("你好"))
        assertTrue(text.endsWith("--BOUND--\r\n"))
        assertEquals("multipart/form-data; boundary=BOUND", body.contentType)
    }

    @Test
    fun `文件字段按 base64 解码并带 filename 和 contentType`() {
        val payload = "hello-file".toByteArray()
        val b64 = java.util.Base64.getEncoder().encodeToString(payload)
        val form = json.parseToJsonElement(
            """{"file":{"base64":"$b64","filename":"a.bin","contentType":"application/octet-stream"}}""",
        ).jsonObject
        val body = LxMultipart.build(form, boundary = "BOUND")
        val bytes = body.bytes
        val latin = bytes.toString(Charsets.ISO_8859_1)
        assertTrue(latin.contains("name=\"file\"; filename=\"a.bin\""))
        assertTrue(latin.contains("Content-Type: application/octet-stream"))
        // 原始字节必须原样出现
        val needle = "hello-file".toByteArray()
        assertTrue(indexOf(bytes, needle) >= 0)
    }

    @Test
    fun `base64 输出可直接作为 host bodyType=base64`() {
        val form = json.parseToJsonElement("""{"k":"v"}""").jsonObject
        val body = LxMultipart.build(form, boundary = "B")
        val decoded = java.util.Base64.getDecoder().decode(body.base64())
        assertTrue(decoded.contentEquals(body.bytes))
    }

    private fun indexOf(haystack: ByteArray, needle: ByteArray): Int {
        if (needle.isEmpty() || haystack.size < needle.size) return -1
        outer@ for (i in 0..haystack.size - needle.size) {
            for (j in needle.indices) if (haystack[i + j] != needle[j]) continue@outer
            return i
        }
        return -1
    }
}
