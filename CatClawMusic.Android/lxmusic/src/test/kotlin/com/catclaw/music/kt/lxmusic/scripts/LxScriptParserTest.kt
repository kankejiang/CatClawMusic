package com.catclaw.music.kt.lxmusic.scripts

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** 真实 lx 脚本的元信息解析：JSDoc `@name` 格式 + 老式 `[Script]` 格式都要认。 */
class LxScriptParserTest {

    @Test
    fun `解析 lx 移动端 JSDoc 格式`() {
        val script = """
            /**
             * @name 聚合API接口
             * @description 理论可听全平台
             * @version v2.0.0
             * @author lerd
             * @homepage https://example.com
             */
            const {EVENT_NAMES} = globalThis.lx
        """.trimIndent()
        val info = LxScriptParser.parse(script)
        assertEquals("聚合API接口", info.name)
        assertEquals("理论可听全平台", info.description)
        assertEquals("v2.0.0", info.version)
        assertEquals("lerd", info.author)
        assertEquals("https://example.com", info.homepage)
    }

    @Test
    fun `解析老式 Script 段格式`() {
        val script = """
            /*
             [Script]
             name = 演示源
             version = 1.0.0
             */
            lx.on('request', () => {})
        """.trimIndent()
        val info = LxScriptParser.parse(script)
        assertEquals("演示源", info.name)
        assertEquals("1.0.0", info.version)
    }

    @Test
    fun `JSDoc 字段超长按 lx 规则截断`() {
        val longName = "源".repeat(40)
        val script = "/**\n * @name $longName\n * @version 1.0\n */\nlx.on('request', () => {})"
        val info = LxScriptParser.parse(script)
        assertEquals(24, info.name.length)
    }

    @Test
    fun `没有元信息时用哈希 id 与占位名`() {
        val script = "lx.on('request', () => {})"
        val info = LxScriptParser.parse(script)
        assertTrue(info.id.isNotBlank())
        assertTrue(info.name.startsWith("user_api_"))
    }

    @Test
    fun `真实脚本的 JSDoc 头能被识别`() {
        val script = """
            /*!
             * @name 念心音源
             * @description 念心
             * @version V1.0.1
             * @author 念心
             */
            const {EVENT_NAMES} = globalThis.lx
        """.trimIndent()
        val info = LxScriptParser.parse(script)
        assertEquals("念心音源", info.name)
        assertEquals("V1.0.1", info.version)
    }
}
