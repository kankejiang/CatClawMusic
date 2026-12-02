package com.catclaw.music.kt.lxmusic.scripts

import java.security.MessageDigest

/**
 * 解析 lx 用户音源脚本头部的元信息。
 *
 * 支持 lx 生态里真实存在的两种写法（按优先级）：
 *
 * 1. 老式 `[Script]` 段（本移植最初的格式），放在脚本开头的块注释里：
 *    一行 `[Script]`，随后每行 `key = value`（name/version/author/description/homepage）。
 * 2. lx 移动端实际使用的 JSDoc 写法（`utils/data.ts#matchInfo`）：
 *    脚本开头的块注释里每行 `* @key value`，key 取 name/description/author/homepage/version。
 *    该格式被脚本自身通过 `lx.currentScriptInfo` 读取并校验（有的脚本元信息不全直接拒绝初始化），
 *    字段超长按 lx 规则截断（name 24 / description 36 / author 56 / version 36 / homepage 1024）。
 *
 * 两种都没有也接受：id 用源码哈希，名字给占位，方便用户先导入再排查。
 */
object LxScriptParser {

    private val INFO_MAX = mapOf(
        "name" to 24,
        "description" to 36,
        "author" to 56,
        "homepage" to 1024,
        "version" to 36,
    )

    private val ATTR = Regex("""^\s*\*\s*@(\w+)\s+(.+)$""")
    private val LEADING_NAME_ATTR = Regex("""(?m)^\s*\*\s*@name\s+\S""")
    private val LEADING_BLOCK = Regex("""^/\*[\s\S]+?\*/""")

    fun parse(script: String): LxScriptInfo {
        val meta = LinkedHashMap<String, String>()
        extractBracketMeta(script).forEach { (k, v) -> meta[k] = v }
        extractAtMeta(script).forEach { (k, v) -> meta.putIfAbsent(k, v) }

        val id = meta["id"]?.takeIf { it.isNotBlank() } ?: md5(script).take(16)
        val name = meta["name"]?.takeIf { it.isNotBlank() }
            ?: "user_api_${System.currentTimeMillis() % 100000}"
        return LxScriptInfo(
            id = id,
            name = name.take(INFO_MAX.getValue("name")),
            description = meta["description"].orEmpty(),
            version = meta["version"].orEmpty(),
            author = meta["author"].orEmpty(),
            homepage = meta["homepage"].orEmpty(),
            script = script,
            enabled = true,
        )
    }

    /**
     * 判断一段文本是否像 lx 音源脚本。
     *
     * 不能只认 `lx.on(` / `lx.send(`：真实分发的脚本普遍被 jsjiami 等混淆，
     * 写法是 `const {EVENT_NAMES,request,on,send}=globalThis['\x6c\x78']` 再调用
     * 解构出来的 `on/send`，源码里根本没有 `lx.on` 字面量。
     * 这里按「有 lx 全局 + 有 lx API 特征」判断，兼容明文与混淆两种。
     */
    fun looksLikeScript(script: String): Boolean {
        if (script.isBlank()) return false
        if (script.contains("[Script]")) return true
        if (LEADING_NAME_ATTR.containsMatchIn(script)) return true
        val hasLxGlobal = script.contains("globalThis") &&
            (
                script.contains("lx") ||
                    script.contains("\\x6c\\x78") ||
                    script.contains("EVENT_NAMES")
                )
        val hasLxApi = script.contains("lx.on") || script.contains("lx.send") ||
            script.contains("EVENT_NAMES") || script.contains("musicUrl") ||
            script.contains("request")
        return hasLxGlobal && hasLxApi
    }

    private fun extractBracketMeta(script: String): Map<String, String> {
        val start = script.indexOf("[Script]")
        if (start < 0) return emptyMap()
        val out = LinkedHashMap<String, String>()
        script.substring(start + "[Script]".length).lineSequence()
            .take(40)
            .forEach { raw ->
                val line = raw.trim().removeSuffix("*/").trim()
                if (line.isEmpty()) return@forEach
                if (line.startsWith("[") && !line.startsWith("[Script]")) return@forEach
                val idx = line.indexOf('=')
                if (idx <= 0) return@forEach
                val key = line.substring(0, idx).trim().lowercase()
                val value = line.substring(idx + 1).trim()
                if (key.isNotEmpty() && value.isNotEmpty()) out.putIfAbsent(key, value)
            }
        return out
    }

    /** lx 移动端 `matchInfo` 同款：只认脚本开头的块注释里的 `* @key value`。 */
    private fun extractAtMeta(script: String): Map<String, String> {
        val block = LEADING_BLOCK.find(script)?.value ?: return emptyMap()
        val out = LinkedHashMap<String, String>()
        block.lineSequence().forEach { line ->
            val match = ATTR.find(line) ?: return@forEach
            val key = match.groupValues[1].lowercase()
            val max = INFO_MAX[key] ?: return@forEach
            val value = match.groupValues[2].trim().take(max)
            if (value.isNotEmpty()) out.putIfAbsent(key, value)
        }
        return out
    }

    private fun md5(text: String): String =
        MessageDigest.getInstance("MD5").digest(text.toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it) }
}
