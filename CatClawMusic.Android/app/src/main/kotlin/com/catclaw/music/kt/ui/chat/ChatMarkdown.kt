package com.catclaw.music.kt.ui.chat

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/**
 * 聊天回复的 Markdown 轻量渲染（DSH Go 同款「文档式」观感）。
 *
 * Yuki 的模型回复通常是 Markdown，但旧版聊天页直接当纯文本塞进气泡，
 * 列表/加粗/代码块全变成一堆 `**`。这里只解析 IM 对话里真正常见的子集，
 * 不引第三方库、不做完整 CommonMark：
 *  - 标题 `#` / `##` / `###`
 *  - 有序 / 无序列表（支持一层缩进）
 *  - 代码块 ``` 与行内 `code`
 *  - 引用 `>`、分隔线 `---`
 *  - 行内 **加粗**、*斜体*、~~删除线~~、[链接](url)（链接只上色，不跳转）
 *
 * 块与块之间统一 9dp 间距；颜色跟随主题 palette，所以深浅主题/自定义背景都协调。
 */
@Composable
internal fun ChatMarkdown(
    content: String,
    body: Color,
    muted: Color,
    link: Color,
    modifier: Modifier = Modifier,
) {
    val blocks = remember(content, link) { parseMarkdown(content, link) }
    Column(modifier = modifier, verticalArrangement = Arrangement.spacedBy(9.dp)) {
        blocks.forEach { block ->
            when (block) {
                is MdBlock.Paragraph -> Text(
                    text = block.text,
                    fontSize = 14.5.sp,
                    lineHeight = 23.sp,
                    color = body,
                )

                is MdBlock.Heading -> Text(
                    text = block.text,
                    fontSize = if (block.level <= 1) 17.sp else 15.5.sp,
                    lineHeight = 24.sp,
                    fontWeight = FontWeight.Bold,
                    color = body,
                )

                is MdBlock.Bullet -> Row(verticalAlignment = Alignment.Top) {
                    Text(
                        text = "•",
                        fontSize = 14.5.sp,
                        lineHeight = 23.sp,
                        color = muted,
                        modifier = Modifier
                            .width(if (block.depth > 0) 26.dp else 16.dp)
                            .padding(start = if (block.depth > 0) 10.dp else 0.dp),
                    )
                    Text(
                        text = block.text,
                        fontSize = 14.5.sp,
                        lineHeight = 23.sp,
                        color = body,
                        modifier = Modifier.weight(1f),
                    )
                }

                is MdBlock.Ordered -> Row(verticalAlignment = Alignment.Top) {
                    Text(
                        text = "${block.number}.",
                        fontSize = 14.5.sp,
                        lineHeight = 23.sp,
                        color = muted,
                        modifier = Modifier.width(22.dp),
                    )
                    Text(
                        text = block.text,
                        fontSize = 14.5.sp,
                        lineHeight = 23.sp,
                        color = body,
                        modifier = Modifier.weight(1f),
                    )
                }

                is MdBlock.Code -> Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(muted.copy(alpha = 0.08f), RoundedCornerShape(10.dp))
                        .padding(horizontal = 11.dp, vertical = 9.dp),
                ) {
                    Text(
                        text = block.code.trimEnd('\n'),
                        fontSize = 12.5.sp,
                        lineHeight = 19.sp,
                        color = body.copy(alpha = 0.92f),
                        fontFamily = FontFamily.Monospace,
                    )
                }

                is MdBlock.Quote -> Text(
                    text = block.text,
                    fontSize = 13.5.sp,
                    lineHeight = 21.sp,
                    color = muted,
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(muted.copy(alpha = 0.06f), RoundedCornerShape(10.dp))
                        .padding(horizontal = 11.dp, vertical = 8.dp),
                )

                MdBlock.Divider -> Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(1.dp)
                        .background(muted.copy(alpha = 0.14f)),
                )
            }
        }
    }
}

private sealed interface MdBlock {
    data class Paragraph(val text: AnnotatedString) : MdBlock
    data class Heading(val level: Int, val text: AnnotatedString) : MdBlock
    data class Bullet(val text: AnnotatedString, val depth: Int) : MdBlock
    data class Ordered(val number: Int, val text: AnnotatedString) : MdBlock
    data class Code(val code: String) : MdBlock
    data class Quote(val text: AnnotatedString) : MdBlock
    data object Divider : MdBlock
}

private fun parseMarkdown(source: String, linkColor: Color): List<MdBlock> {
    if (source.isBlank()) return emptyList()
    val blocks = mutableListOf<MdBlock>()
    val paragraph = StringBuilder()
    var inCode = false
    val code = StringBuilder()

    fun flushParagraph() {
        if (paragraph.isNotBlank()) {
            blocks += MdBlock.Paragraph(inline(paragraph.toString().trimEnd(), linkColor))
            paragraph.clear()
        }
    }

    source.replace("\r\n", "\n").split('\n').forEach { raw ->
        val line = raw.trimEnd()
        if (inCode) {
            if (line.trimStart().startsWith("```")) {
                inCode = false
                blocks += MdBlock.Code(code.toString())
                code.clear()
            } else {
                code.append(line).append('\n')
            }
            return@forEach
        }
        val trimmed = line.trimStart()
        when {
            trimmed.startsWith("```") -> {
                flushParagraph()
                inCode = true
            }

            trimmed.isEmpty() -> flushParagraph()

            trimmed == "---" || trimmed == "***" || trimmed == "___" -> {
                flushParagraph()
                blocks += MdBlock.Divider
            }

            Regex("^(#{1,4})\\s+(.*)$").find(trimmed) != null -> {
                flushParagraph()
                val m = Regex("^(#{1,4})\\s+(.*)$").find(trimmed)!!
                blocks += MdBlock.Heading(m.groupValues[1].length, inline(m.groupValues[2], linkColor))
            }

            trimmed.startsWith(">") -> {
                flushParagraph()
                blocks += MdBlock.Quote(inline(trimmed.removePrefix(">").trimStart(), linkColor))
            }

            Regex("^\\s*[-*•]\\s+(.*)$").matches(line) -> {
                flushParagraph()
                val content = Regex("^\\s*[-*•]\\s+(.*)$").find(line)!!.groupValues[1]
                blocks += MdBlock.Bullet(inline(content, linkColor), depth = line.length - trimmed.length)
            }

            Regex("^\\s*(\\d+)[.)]\\s+(.*)$").matches(line) -> {
                flushParagraph()
                val m = Regex("^\\s*(\\d+)[.)]\\s+(.*)$").find(line)!!
                blocks += MdBlock.Ordered(m.groupValues[1].toIntOrNull() ?: 1, inline(m.groupValues[2], linkColor))
            }

            else -> {
                if (paragraph.isNotEmpty()) paragraph.append('\n')
                paragraph.append(line.trim())
            }
        }
    }
    if (inCode && code.isNotBlank()) blocks += MdBlock.Code(code.toString())
    flushParagraph()
    return blocks
}

/** 行内语法。链接只保留文字并上色，聊天里不打开外链（避免 WebView/浏览器跳转打断对话） */
private fun inline(raw: String, linkColor: Color): AnnotatedString = buildAnnotatedString {
    var i = 0
    val text = raw
    while (i < text.length) {
        when {
            text.startsWith("**", i) || text.startsWith("__", i) -> {
                val marker = text.substring(i, i + 2)
                val end = text.indexOf(marker, i + 2)
                if (end > i + 2) {
                    withStyle(SpanStyle(fontWeight = FontWeight.Bold)) { append(text.substring(i + 2, end)) }
                    i = end + 2
                } else {
                    append(marker)
                    i += 2
                }
            }

            text[i] == '`' -> {
                val end = text.indexOf('`', i + 1)
                if (end > i + 1) {
                    withStyle(
                        SpanStyle(
                            fontFamily = FontFamily.Monospace,
                            fontSize = 13.sp,
                            background = Color.White.copy(alpha = 0.08f),
                        ),
                    ) { append(text.substring(i + 1, end)) }
                    i = end + 1
                } else {
                    append('`')
                    i++
                }
            }

            text.startsWith("~~", i) -> {
                val end = text.indexOf("~~", i + 2)
                if (end > i + 2) {
                    withStyle(SpanStyle(textDecoration = TextDecoration.LineThrough)) {
                        append(text.substring(i + 2, end))
                    }
                    i = end + 2
                } else {
                    append("~~")
                    i += 2
                }
            }

            text[i] == '*' -> {
                val end = text.indexOf('*', i + 1)
                if (end > i + 1) {
                    withStyle(SpanStyle(fontStyle = FontStyle.Italic)) { append(text.substring(i + 1, end)) }
                    i = end + 1
                } else {
                    append('*')
                    i++
                }
            }

            text[i] == '[' -> {
                val close = text.indexOf(']', i + 1)
                if (close > i + 1 && close + 1 < text.length && text[close + 1] == '(') {
                    val paren = text.indexOf(')', close + 2)
                    if (paren > close) {
                        withStyle(SpanStyle(fontWeight = FontWeight.Medium, color = linkColor)) {
                            append(text.substring(i + 1, close))
                        }
                        i = paren + 1
                    } else {
                        append(text[i])
                        i++
                    }
                } else {
                    append(text[i])
                    i++
                }
            }

            else -> {
                append(text[i])
                i++
            }
        }
    }
}
