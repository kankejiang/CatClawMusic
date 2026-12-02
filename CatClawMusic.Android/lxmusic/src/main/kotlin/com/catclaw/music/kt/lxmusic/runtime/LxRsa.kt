package com.catclaw.music.kt.lxmusic.runtime

import java.security.KeyFactory
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import javax.crypto.Cipher

/**
 * 用户脚本 `lx.utils.rsaEncrypt` 的宿主实现（对齐 lx Android 的 `RSA.java`）。
 *
 * lx 的 preload 会把公钥 PEM 头尾去掉、正文（X509 SubjectPublicKeyInfo 的 base64）传进来，
 * 明文是 base64 的字节串；这里用公钥做 RSA 加密后返回 base64（无换行）。
 * 与 lx 一致：失败返回空串，不抛异常（脚本侧只拿到空 Buffer）。
 *
 * 参数 padding 来自 preload 的 `RSA_PADDING`，取值也是 Java transformation 名字；
 * 为容错再接受去掉 `RSA/ECB/` 前缀的短名。
 */
object LxRsa {

    private val transformations = mapOf(
        "RSA/ECB/NoPadding" to "RSA/ECB/NoPadding",
        "RSA/ECB/PKCS1Padding" to "RSA/ECB/PKCS1Padding",
        "RSA/ECB/OAEPWithSHA1AndMGF1Padding" to "RSA/ECB/OAEPWithSHA1AndMGF1Padding",
        "NoPadding" to "RSA/ECB/NoPadding",
        "PKCS1Padding" to "RSA/ECB/PKCS1Padding",
        "OAEPWithSHA1AndMGF1Padding" to "RSA/ECB/OAEPWithSHA1AndMGF1Padding",
    )

    /** lx 的 `utils_rsa_encrypt`：入参/出参都是 base64 字符串。 */
    fun encrypt(plainBase64: String, publicKeyBase64: String, padding: String): String = runCatching {
        val transformation = transformations[padding]
            ?: padding.takeIf { it.contains('/') }
            ?: "RSA/ECB/NoPadding"
        val keyBytes = Base64.getDecoder().decode(publicKeyBase64.trim())
        val key = KeyFactory.getInstance("RSA").generatePublic(X509EncodedKeySpec(keyBytes))
        val cipher = Cipher.getInstance(transformation)
        cipher.init(Cipher.ENCRYPT_MODE, key)
        val encrypted = cipher.doFinal(Base64.getDecoder().decode(plainBase64))
        Base64.getEncoder().encodeToString(encrypted)
    }.getOrDefault("")
}
