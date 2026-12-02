package com.catclaw.music.kt.lxmusic.runtime

import java.security.KeyPair
import java.security.KeyPairGenerator
import java.util.Base64
import javax.crypto.Cipher
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * [LxRsa] 的 JVM 单测：用临时 RSA 密钥对做加密/解密回环，
 * 校验 lx preload 传参形态（X509 公钥 base64 + 明文 base64 + padding 名）不会 regression。
 */
class LxRsaTest {

    private val keyPair: KeyPair by lazy {
        KeyPairGenerator.getInstance("RSA").apply { initialize(2048) }.generateKeyPair()
    }

    private fun publicKeyBase64(): String =
        Base64.getEncoder().encodeToString(keyPair.public.encoded)

    private fun plainBase64(size: Int): String {
        val bytes = ByteArray(size) { (it * 31 + 7).toByte() }
        return Base64.getEncoder().encodeToString(bytes)
    }

    private fun decrypt(encryptedBase64: String, padding: String): ByteArray {
        val cipher = Cipher.getInstance(padding)
        cipher.init(Cipher.DECRYPT_MODE, keyPair.private)
        return cipher.doFinal(Base64.getDecoder().decode(encryptedBase64))
    }

    @Test
    fun `OAEP 加密可被私钥解回原文`() {
        val plain = plainBase64(64)
        val encrypted = LxRsa.encrypt(plain, publicKeyBase64(), "RSA/ECB/OAEPWithSHA1AndMGF1Padding")
        assertTrue("encrypted empty", encrypted.isNotEmpty())
        assertEquals(plain, Base64.getEncoder().encodeToString(decrypt(encrypted, "RSA/ECB/OAEPWithSHA1AndMGF1Padding")))
    }

    @Test
    fun `PKCS1 加密可被私钥解回原文`() {
        val plain = plainBase64(100)
        val encrypted = LxRsa.encrypt(plain, publicKeyBase64(), "RSA/ECB/PKCS1Padding")
        assertTrue("encrypted empty", encrypted.isNotEmpty())
        assertEquals(plain, Base64.getEncoder().encodeToString(decrypt(encrypted, "RSA/ECB/PKCS1Padding")))
    }

    @Test
    fun `NoPadding 整块字节能回环（lx preload 用的就是这个模式）`() {
        // 2048 bit = 256 字节，NoPadding 要求明文正好一个模长块
        val plain = plainBase64(256)
        val encrypted = LxRsa.encrypt(plain, publicKeyBase64(), "RSA/ECB/NoPadding")
        assertTrue("encrypted empty", encrypted.isNotEmpty())
        assertEquals(plain, Base64.getEncoder().encodeToString(decrypt(encrypted, "RSA/ECB/NoPadding")))
    }

    @Test
    fun `公钥非法时返回空串而不是抛异常`() {
        assertEquals("", LxRsa.encrypt(plainBase64(16), "not-a-key", "RSA/ECB/PKCS1Padding"))
    }
}
