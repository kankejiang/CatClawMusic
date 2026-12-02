package com.catclaw.music.kt.lxmusic.scripts

/**
 * 暴露给用户脚本沙箱的宿主接口（`globalThis.__lxNative`）。
 *
 * 与 lx `user-api-preload.js` 一一对应；所有调用都发生在 JS 线程。
 * 返回类型只用 String（QuickJS 绑定不支持可空/对象）。
 */
interface LxNativeBridge {
    /** 脚本 -> 宿主的事件通道（init / request / response / cancelRequest / showUpdateAlert / log）。 */
    fun nativeCall(key: String, action: String, data: String): String

    fun setTimeout(id: Int, timeoutMs: Int)

    fun utilsStr2B64(text: String): String
    fun utilsB642Buf(base64: String): String
    fun utilsStr2Md5(text: String): String
    fun utilsAesEncrypt(textBase64: String, keyBase64: String, ivBase64: String, mode: String): String
    fun utilsRsaEncrypt(textBase64: String, keyBase64: String, padding: String): String
}
