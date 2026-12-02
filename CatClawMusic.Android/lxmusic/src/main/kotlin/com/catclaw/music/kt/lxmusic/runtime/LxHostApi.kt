package com.catclaw.music.kt.lxmusic.runtime

/**
 * 暴露给 JS 的宿主能力（`globalThis.__lxHost`）。
 *
 * 约定与 `:lyrico` 一致：**只收发 String / 基本类型**，结构化数据一律用 JSON 字符串，
 * 避免 QuickJS 绑定的对象映射问题。
 *
 * 注意：所有方法都是同步阻塞的。lx 的调用链在 JS 侧被「同步化打包」处理，
 * 所以这里同步返回即可，不需要回调或 Future。
 */
interface LxHostApi {
    /**
     * 执行一次 HTTP 请求。
     *
     * 入参 JSON：`{method,url,headers,bodyType:"none|text|base64",body,binary,timeoutMs,followRedirects}`
     * 返回 JSON：`{code,statusText,url,headers:{k:[v]},bodyText,bodyBase64}`；失败时 `{error}`。
     */
    fun httpRequest(reqJson: String): String

    /** 小写十六进制 MD5。 */
    fun md5(text: String): String

    /**
     * AES 加密：`text`、`key`、`iv` 均为 base64，返回 base64 密文。
     * `mode` 取 lx 的取值：`AES`（=ECB/PKCS5）或 `AES/CBC/PKCS7Padding`。
     */
    fun aesEncrypt(text: String, key: String, iv: String, mode: String): String

    /** AES 解密：`text` 为 base64 密文，返回 UTF-8 明文。 */
    fun aesDecrypt(text: String, key: String, iv: String, mode: String): String

    fun base64EncodeUtf8(text: String): String
    fun base64DecodeUtf8(base64: String): String

    /** `bytesJson` 是 `[0..255]` 的 JSON 数组，返回 base64。 */
    fun base64EncodeBytes(bytesJson: String): String

    /** 返回 `[0..255]` 的 JSON 数组。 */
    fun base64DecodeBytes(base64: String): String

    fun log(level: String, tag: String, message: String)

    fun nowMs(): Double

    fun appVersion(): String
}
