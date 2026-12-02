package com.catclaw.music.kt.lxmusic.scripts

import java.io.ByteArrayOutputStream
import java.util.Base64
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * `lx.request({ formData })` → multipart/form-data 请求体。
 *
 * lx 桌面端把 `formData` 当普通对象用：字段值是字符串（普通表单域），或
 * `{ base64, filename, contentType }`（文件域）。移动端 preload 会把 `formData` 原样
 * 透传给宿主，所以这里负责把它编码成合法的 multipart 字节，宿主按 `bodyType=base64` 发送。
 */
object LxMultipart {

    fun build(formData: JsonObject, boundary: String = newBoundary()): MultipartBody {
        val out = ByteArrayOutputStream()
        for ((name, value) in formData) {
            val obj = (value as? JsonObject)
            if (obj != null && obj.containsKey("base64")) {
                val fileName = obj.stringOrNull("filename") ?: name
                val contentType = obj.stringOrNull("contentType") ?: "application/octet-stream"
                writeFilePart(out, boundary, name, fileName, contentType, decode(obj.stringOrNull("base64")))
            } else {
                val text = if (value is JsonPrimitive) value.contentOrNull.orEmpty() else value.toString()
                writeTextPart(out, boundary, name, text)
            }
        }
        out.write("--$boundary--\r\n".toByteArray(Charsets.UTF_8))
        return MultipartBody(
            boundary = boundary,
            bytes = out.toByteArray(),
            contentType = "multipart/form-data; boundary=$boundary",
        )
    }

    data class MultipartBody(
        val boundary: String,
        val bytes: ByteArray,
        val contentType: String,
    ) {
        fun base64(): String = Base64.getEncoder().encodeToString(bytes)
    }

    fun newBoundary(): String = "----CatClawBoundary${System.nanoTime().toString(16)}"

    private fun writeTextPart(out: ByteArrayOutputStream, boundary: String, name: String, text: String) {
        out.write(
            (
                "--$boundary\r\n" +
                    "Content-Disposition: form-data; name=\"${escape(name)}\"\r\n" +
                    "Content-Type: text/plain; charset=UTF-8\r\n\r\n"
                ).toByteArray(Charsets.UTF_8),
        )
        out.write(text.toByteArray(Charsets.UTF_8))
        out.write("\r\n".toByteArray(Charsets.UTF_8))
    }

    private fun writeFilePart(
        out: ByteArrayOutputStream,
        boundary: String,
        name: String,
        fileName: String,
        contentType: String,
        bytes: ByteArray,
    ) {
        out.write(
            (
                "--$boundary\r\n" +
                    "Content-Disposition: form-data; name=\"${escape(name)}\"; filename=\"${escape(fileName)}\"\r\n" +
                    "Content-Type: $contentType\r\n\r\n"
                ).toByteArray(Charsets.UTF_8),
        )
        out.write(bytes)
        out.write("\r\n".toByteArray(Charsets.UTF_8))
    }

    private fun decode(base64: String?): ByteArray =
        runCatching { Base64.getMimeDecoder().decode(base64.orEmpty()) }.getOrDefault(ByteArray(0))

    private fun escape(value: String): String =
        value.replace("\\", "\\\\").replace("\"", "\\\"").replace("\r", "").replace("\n", "")

    private fun JsonObject.stringOrNull(key: String): String? =
        runCatching { this[key]?.jsonPrimitive?.contentOrNull }.getOrNull()?.takeIf { it.isNotEmpty() }
}
