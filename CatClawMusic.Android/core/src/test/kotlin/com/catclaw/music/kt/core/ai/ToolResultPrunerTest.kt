package com.catclaw.music.kt.core.ai

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ToolResultPrunerTest {

    @Test
    fun `short result is untouched`() {
        assertEquals("""{"ok":true}""", ToolResultPruner.prune("""{"ok":true}"""))
    }

    @Test
    fun `long json keeps valid structure and marks truncation`() {
        val content = "长".repeat(20_000)
        val source = """{"ok":true,"content":"$content","id":7}"""
        val pruned = ToolResultPruner.prune(source)

        val obj = Json.parseToJsonElement(pruned) as JsonObject
        assertEquals(true, obj["_truncated"]?.jsonPrimitive?.booleanOrNull)
        assertEquals(7, obj["id"]?.jsonPrimitive?.content?.toInt())
        assertTrue((obj["content"] as JsonPrimitive).content.length < content.length)
        assertTrue(pruned.length <= ToolResultPruner.THRESHOLD_CHARS)
    }

    @Test
    fun `non json keeps head and tail`() {
        val source = "H".repeat(10_000) + "TAIL"
        val pruned = ToolResultPruner.prune(source)
        assertTrue(pruned.startsWith("H"))
        assertTrue(pruned.contains("结果已裁剪"))
        assertTrue(pruned.endsWith("TAIL"))
        assertTrue(pruned.length < source.length)
    }
}
