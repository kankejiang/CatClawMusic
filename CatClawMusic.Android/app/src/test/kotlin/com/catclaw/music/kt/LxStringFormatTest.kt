package com.catclaw.music.kt

import java.io.File
import java.util.IllegalFormatConversionException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * LX 文案的格式符闸门。
 *
 * 真机事故（2026-12-01）：点 LX「歌单」tab 闪退，栈为
 * `IllegalFormatConversionException: d != java.lang.String`——歌单的 `songCount`
 * 本身是字符串，却传给了 `%1$d` 的 `lx_song_count`（i18n 时引错键）。
 * 这里做三件事，防止同类问题再进 release：
 * 1. 所有带格式符的 `lx_*` 文案按格式符类型造参数 format 一遍；
 * 2. 中英文格式符序列必须一致；
 * 3. 把「数量是 Int 用 %d / 数量是 String 用 %s」的契约钉死。
 */
class LxStringFormatTest {

    private val resDir by lazy {
        File("src/main/res").takeIf { it.isDirectory }
            ?: File("app/src/main/res").takeIf { it.isDirectory }
            ?: error("找不到 res 目录（测试工作目录应为 :app 模块根）")
    }

    private fun strings(dir: String): Map<String, String> {
        val file = File(resDir, "$dir/strings.xml")
        assertTrue("资源文件不存在: ${file.absolutePath}", file.isFile)
        val text = file.readText()
        return Regex("""<string name="([^"]+)"[^>]*>(.*?)</string>""", RegexOption.DOT_MATCHES_ALL)
            .findAll(text)
            .associate { m -> m.groupValues[1] to unescape(m.groupValues[2]) }
    }

    private fun unescape(raw: String): String = raw
        .replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&amp;", "&")
        .replace("\\'", "'")
        .replace("\\\"", "\"")
        .replace("\\n", "\n")

    /** 按格式符造参数：%d→Int，%s→String，%f→Double；同时返回规格序列（去重按出现顺序）。 */
    private fun sampleArgs(format: String): Pair<Array<Any>, List<String>> {
        val specs = Regex("""%(\d+)\$([dsf])""").findAll(format).toList()
        val args = arrayOfNulls<Any>(specs.size)
        specs.forEachIndexed { index, m ->
            args[index] = when (m.groupValues[2]) {
                "d" -> 1
                "f" -> 1.0
                else -> "x"
            }
        }
        assertTrue("不支持的位置参数写法: $format", args.all { it != null })
        return args.requireNoNulls() to specs.map { it.groupValues[2] }
    }

    @Test
    fun `所有带格式符的 LX 文案都能按类型 format`() {
        listOf("values", "values-en").forEach { dir ->
            strings(dir).filterKeys { it.startsWith("lx_") }.forEach { (key, value) ->
                if ('%' !in value) return@forEach
                val (args, _) = sampleArgs(value)
                runCatching { String.format(value, *args) }
                    .onFailure { fail("$dir/$key 格式符与参数不匹配: $value -> ${it.message}") }
            }
        }
    }

    @Test
    fun `中英文格式符序列保持一致`() {
        val zh = strings("values").filterKeys { it.startsWith("lx_") }
        val en = strings("values-en").filterKeys { it.startsWith("lx_") }
        zh.forEach { (key, value) ->
            val enValue = en[key] ?: return@forEach
            val zhSpecs = sampleArgs(value).second
            val enSpecs = sampleArgs(enValue).second
            assertEquals("$key 中英文格式符不一致", zhSpecs, enSpecs)
        }
    }

    @Test
    fun `歌单歌曲数的 String 版本与 Int 版本各自成立`() {
        val zh = strings("values")
        val intFormat = zh["lx_song_count"] ?: error("缺 lx_song_count")
        val textFormat = zh["lx_song_count_text"] ?: error("缺 lx_song_count_text（String 版）")

        // 正确用法
        String.format(intFormat, 235)
        String.format(textFormat, "235")

        // %s 对 Int 是宽容的（会格式化成字符串），所以只钉 %d 的严格性；
        // `%d` 收到 String 抛 IllegalFormatConversionException —— 这正是真机闪退的根因，
        // 若未来有人把 text 版也写成 %d，这里会先红。
        assertTrue(String.format(textFormat, 235).contains("235"))
        assertThrows(IllegalFormatConversionException::class.java) {
            String.format(intFormat, "235")
        }
    }

    private fun fail(message: String): Nothing = throw AssertionError(message)
}
