package com.catclaw.music.kt.lxmusic.runtime

import android.util.Base64
import com.catclaw.music.kt.core.diagnostic.AppLog
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.add
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import okhttp3.Cookie
import okhttp3.CookieJar
import okhttp3.HttpUrl
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * [LxHostApi] 的 Android 实现：OkHttp + JDK crypto/base64。
 *
 * Cookie 只存内存（按 host + name），进程重启后重新协商；lx 的源实现没有要求持久化。
 */
class LxHost(
    private val client: OkHttpClient = defaultClient(),
    private val defaultUserAgent: String = DEFAULT_USER_AGENT,
) : LxHostApi {

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    private val cookieJar = object : CookieJar {
        private val store = ConcurrentHashMap<String, List<Cookie>>()

        override fun saveFromResponse(url: HttpUrl, cookies: List<Cookie>) {
            if (cookies.isEmpty()) return
            store[url.host] = cookies
        }

        override fun loadForRequest(url: HttpUrl): List<Cookie> =
            store[url.host].orEmpty().filter { it.matches(url) }
    }

    private val http: OkHttpClient = client.newBuilder().cookieJar(cookieJar).build()

    // ───────────────────────────── http ─────────────────────────────

    override fun httpRequest(reqJson: String): String {
        val req = runCatching { json.parseToJsonElement(reqJson).jsonObject }.getOrNull()
            ?: return """{"error":"invalid request json"}"""
        val url = req["url"]?.jsonPrimitive?.contentOrNull ?: return """{"error":"missing url"}"""
        val method = (req["method"]?.jsonPrimitive?.contentOrNull ?: "GET").uppercase()
        val timeoutMs = req["timeoutMs"]?.jsonPrimitive?.contentOrNull?.toLongOrNull() ?: 15_000L
        val followRedirects = req["followRedirects"]?.jsonPrimitive?.contentOrNull?.toBooleanStrictOrNull() ?: true

        val headers = (req["headers"] as? JsonObject) ?: JsonObject(emptyMap())
        val bodyType = req["bodyType"]?.jsonPrimitive?.contentOrNull ?: "none"
        val body = req["body"]?.jsonPrimitive?.contentOrNull ?: ""

        val builder = Request.Builder().url(url)
        headers.forEach { (name, value) ->
            val text = (value as? JsonPrimitive)?.contentOrNull ?: return@forEach
            if (text.isNotEmpty()) runCatching { builder.header(name, text) }
        }
        if (builder.build().header("User-Agent") == null) builder.header("User-Agent", defaultUserAgent)

        if (method == "POST" || method == "PUT" || method == "PATCH") {
            val contentType = (headers["Content-Type"] as? JsonPrimitive)?.contentOrNull
                ?: (headers["content-type"] as? JsonPrimitive)?.contentOrNull
                ?: "application/json"
            val bytes = if (bodyType == "base64") {
                runCatching { Base64.decode(body, Base64.DEFAULT) }.getOrDefault(ByteArray(0))
            } else {
                body.toByteArray(Charsets.UTF_8)
            }
            builder.method(method, bytes.toRequestBody(contentType.toMediaTypeOrNull()))
        } else {
            builder.method(method, null)
        }

        val call = if (followRedirects) {
            http.newCall(builder.build())
        } else {
            http.newBuilder().followRedirects(false).followSslRedirects(false).build()
                .newCall(builder.build())
        }

        return try {
            call.timeout().timeout(timeoutMs, TimeUnit.MILLISECONDS)
            call.execute().use { resp ->
                val bytes = resp.body?.bytes() ?: ByteArray(0)
                buildJsonObject {
                    put("code", resp.code)
                    put("statusText", resp.message)
                    put("url", resp.request.url.toString())
                    putJsonObject("headers") {
                        resp.headers.toMultimap().forEach { (name, values) ->
                            put(name, buildJsonArray { values.forEach { add(it) } })
                        }
                    }
                    put("bodyText", runCatching { String(bytes, Charsets.UTF_8) }.getOrDefault(""))
                    put("bodyBase64", Base64.encodeToString(bytes, Base64.NO_WRAP))
                }.toString()
            }
        } catch (t: Throwable) {
            AppLog.w(TAG, "http $method $url failed: ${t.message}")
            buildJsonObject {
                put("error", t.message ?: t.javaClass.simpleName)
                put("code", 0)
            }.toString()
        }
    }

    // ───────────────────────────── crypto ───────────────────────────

    override fun md5(text: String): String =
        MessageDigest.getInstance("MD5").digest(text.toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it) }

    override fun aesEncrypt(text: String, key: String, iv: String, mode: String): String =
        runCatching {
            val out = aes(true, Base64.decode(text, Base64.DEFAULT), key, iv, mode)
            Base64.encodeToString(out, Base64.NO_WRAP)
        }.onFailure { AppLog.w(TAG, "aes encrypt failed: ${it.message}") }.getOrDefault("")

    override fun aesDecrypt(text: String, key: String, iv: String, mode: String): String =
        runCatching {
            val out = aes(false, Base64.decode(text, Base64.DEFAULT), key, iv, mode)
            String(out, Charsets.UTF_8)
        }.onFailure { AppLog.w(TAG, "aes decrypt failed: ${it.message}") }.getOrDefault("")

    private fun aes(encrypt: Boolean, data: ByteArray, keyBase64: String, ivBase64: String, mode: String): ByteArray {
        // lx 的 AES_MODE.ECB_128_NoPadding 取值就是 'AES'，等价于默认的 ECB/PKCS5
        val transformation = if (mode == "AES" || mode.isBlank()) "AES/ECB/PKCS5Padding" else mode
        val keyBytes = Base64.decode(keyBase64, Base64.DEFAULT)
        val cipher = Cipher.getInstance(transformation)
        cipher.init(
            if (encrypt) Cipher.ENCRYPT_MODE else Cipher.DECRYPT_MODE,
            SecretKeySpec(keyBytes, "AES"),
            if (ivBase64.isEmpty()) null else IvParameterSpec(ivBytes(ivBase64)),
        )
        return cipher.doFinal(data)
    }

    private fun ivBytes(ivBase64: String): ByteArray {
        val raw = runCatching { Base64.decode(ivBase64, Base64.DEFAULT) }.getOrDefault(ByteArray(0))
        // 与 lx 的 AES.java 一致：iv 不足 16 字节补 0，超长截断
        val out = ByteArray(16)
        raw.copyInto(out, endIndex = minOf(raw.size, 16))
        return out
    }

    // ───────────────────────────── base64 ───────────────────────────

    override fun base64EncodeUtf8(text: String): String =
        Base64.encodeToString(text.toByteArray(Charsets.UTF_8), Base64.NO_WRAP)

    override fun base64DecodeUtf8(base64: String): String =
        runCatching { String(Base64.decode(base64, Base64.DEFAULT), Charsets.UTF_8) }.getOrDefault("")

    override fun base64EncodeBytes(bytesJson: String): String =
        Base64.encodeToString(bytesOf(bytesJson), Base64.NO_WRAP)

    override fun base64DecodeBytes(base64: String): String {
        val data = runCatching { Base64.decode(base64, Base64.DEFAULT) }.getOrDefault(ByteArray(0))
        return buildJsonArray { data.forEach { add(it.toInt() and 0xFF) } }.toString()
    }

    private fun bytesOf(jsonText: String): ByteArray {
        if (jsonText.isBlank()) return ByteArray(0)
        val arr = runCatching { json.parseToJsonElement(jsonText).jsonArray }.getOrNull()
            ?: return ByteArray(0)
        return ByteArray(arr.size) { i -> (arr[i].jsonPrimitive.content.toIntOrNull() ?: 0).toByte() }
    }

    // ───────────────────────────── misc ─────────────────────────────

    override fun log(level: String, tag: String, message: String) {
        when (level) {
            "error" -> AppLog.e(tag, message)
            "warn" -> AppLog.w(tag, message)
            "info" -> AppLog.i(tag, message)
            else -> AppLog.d(tag, message)
        }
    }

    override fun nowMs(): Double = System.currentTimeMillis().toDouble()

    override fun appVersion(): String = APP_VERSION

    companion object {
        private const val TAG = "LxHost"
        private const val APP_VERSION = "2.1.0-lx1.9.4"
        private const val DEFAULT_USER_AGENT =
            "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/69.0.3497.100 Safari/537.36"

        private fun defaultClient(): OkHttpClient = OkHttpClient.Builder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(20, TimeUnit.SECONDS)
            .writeTimeout(20, TimeUnit.SECONDS)
            .build()
    }
}
