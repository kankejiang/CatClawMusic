package com.catclaw.music.kt.lxmusic.scripts

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** `looksLikeScript` 要同时认明文脚本和 jsjiami 混淆脚本。 */
class LxScriptLooksLikeTest {

    @Test
    fun `明文 lx-on-request 脚本被接受`() {
        val script = """
            const lx = globalThis.lx
            lx.on('request', ({source, action}) => {})
            lx.send('inited', {status: true, sources: {}})
        """.trimIndent()
        assertTrue(LxScriptParser.looksLikeScript(script))
    }

    @Test
    fun `jsjiami 混淆脚本被接受`() {
        // 真实混淆脚本的写法：globalThis['\x6c\x78'] + 解构 EVENT_NAMES/request/on/send
        val script = """
            const {EVENT_NAMES:e,request:t,on:r,send:o,env:s,version:d,currentScriptInfo:i,utils:u}=globalThis['\x6c\x78'];
            r(e['request'],({source:Y,action:L,info:{musicInfo:K,type:U}})=>{});
        """.trimIndent()
        assertTrue(LxScriptParser.looksLikeScript(script))
    }

    @Test
    fun `JSDoc 头加 globalThis 的脚本被接受`() {
        val script = """
            /**
             * @name 某音源
             * @version 1.0
             */
            const lx = globalThis.lx
            lx.request('http://a', {}, () => {})
        """.trimIndent()
        assertTrue(LxScriptParser.looksLikeScript(script))
    }

    @Test
    fun `普通文本被拒绝`() {
        assertFalse(LxScriptParser.looksLikeScript("hello world"))
        assertFalse(LxScriptParser.looksLikeScript(""))
        assertFalse(LxScriptParser.looksLikeScript("function add(a,b){return a+b}"))
    }
}
