package com.catclaw.music.kt.ui.chat

import android.content.Context
import android.graphics.Bitmap
import android.graphics.ImageDecoder
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.provider.OpenableColumns
import android.util.Base64
import com.catclaw.music.kt.core.ai.ChatAttachment
import com.catclaw.music.kt.core.ai.ChatAttachmentKind
import java.io.ByteArrayOutputStream
import java.util.UUID
import java.util.zip.ZipInputStream
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 附件无法安全读取时给 UI 的可展示原因。 */
class AttachmentException(message: String) : IllegalArgumentException(message)

private const val IMAGE_MAX_SIDE = 1280
private const val TEXT_MAX_BYTES = 256 * 1024
private const val FILE_MAX_BYTES = 20L * 1024 * 1024
private const val PDF_MAX_PAGES = 5

/** 相册 / 拍照：缩放并压成 JPEG，避免把相机原图整张塞进请求体。 */
suspend fun imageAttachment(context: Context, uri: Uri): ChatAttachment = withContext(Dispatchers.IO) {
    val bitmap = runCatching {
        ImageDecoder.decodeBitmap(ImageDecoder.createSource(context.contentResolver, uri)) { decoder, info, _ ->
            val side = maxOf(info.size.width, info.size.height)
            if (side > IMAGE_MAX_SIDE) {
                val scale = IMAGE_MAX_SIDE.toFloat() / side
                decoder.setTargetSize(
                    (info.size.width * scale).toInt().coerceAtLeast(1),
                    (info.size.height * scale).toInt().coerceAtLeast(1),
                )
            }
            decoder.isMutableRequired = false
        }
    }.getOrElse { throw AttachmentException("无法读取这张图片") }
    bitmapAttachment(bitmap, displayName(context, uri).ifBlank { "image.jpg" })
}

/** 相机预览位图与相册走同一套压缩规则。 */
fun bitmapAttachment(bitmap: Bitmap, name: String = "camera.jpg"): ChatAttachment {
    val scaled = bitmap.scaledTo(IMAGE_MAX_SIDE)
    val bytes = ByteArrayOutputStream().use { out ->
        scaled.compress(Bitmap.CompressFormat.JPEG, 86, out)
        out.toByteArray()
    }
    if (scaled !== bitmap) scaled.recycle()
    return ChatAttachment(
        id = UUID.randomUUID().toString(),
        kind = ChatAttachmentKind.IMAGE,
        name = name,
        mimeType = "image/jpeg",
        sizeBytes = bytes.size.toLong(),
        dataUrl = "data:image/jpeg;base64," + Base64.encodeToString(bytes, Base64.NO_WRAP),
    )
}

/**
 * 文件入口按内容类型走三条真实链路：
 *  - 图片：转成多模态图片附件；
 *  - PDF：渲染前 5 页为图片附件；
 *  - 文本 / JSON / Office Open XML：提取正文作为文件附件。
 * 其它二进制格式明确拒绝，不再出现“选择成功但模型什么都没收到”。
 */
suspend fun fileAttachments(context: Context, uri: Uri): List<ChatAttachment> = withContext(Dispatchers.IO) {
    val name = displayName(context, uri).ifBlank { "attachment" }
    val mime = context.contentResolver.getType(uri).orEmpty().lowercase()
    val size = fileSize(context, uri)
    if (size > FILE_MAX_BYTES) throw AttachmentException("文件超过 20MB，暂时无法发送")
    when {
        mime.startsWith("image/") || name.extension() in IMAGE_EXTENSIONS -> listOf(imageAttachment(context, uri))
        mime == "application/pdf" || name.extension() == "pdf" -> pdfAttachments(context, uri, name)
        mime.startsWith("text/") || mime in TEXT_MIME_TYPES || name.extension() in TEXT_EXTENSIONS ->
            listOf(textAttachment(context, uri, name, mime.ifBlank { "text/plain" }))
        name.extension() in OFFICE_EXTENSIONS -> listOf(officeAttachment(context, uri, name))
        else -> throw AttachmentException("暂不支持这种文件格式，可发送图片、PDF、TXT、Markdown、JSON、CSV 或 Office 文档")
    }
}

private fun textAttachment(context: Context, uri: Uri, name: String, mime: String): ChatAttachment {
    val bytes = context.contentResolver.openInputStream(uri)?.use { input ->
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(16 * 1024)
        var total = 0
        while (total < TEXT_MAX_BYTES) {
            val read = input.read(buffer, 0, minOf(buffer.size, TEXT_MAX_BYTES - total))
            if (read <= 0) break
            out.write(buffer, 0, read)
            total += read
        }
        out.toByteArray()
    } ?: throw AttachmentException("无法读取文件内容")
    val text = bytes.toString(Charsets.UTF_8)
    if (text.isBlank()) throw AttachmentException("文件里没有可读取的文字")
    return ChatAttachment(
        id = UUID.randomUUID().toString(),
        kind = ChatAttachmentKind.FILE,
        name = name,
        mimeType = mime,
        sizeBytes = bytes.size.toLong(),
        textContent = if (bytes.size >= TEXT_MAX_BYTES) "$text\n…[文件内容已截断]" else text,
    )
}

private fun pdfAttachments(context: Context, uri: Uri, name: String): List<ChatAttachment> {
    val descriptor = context.contentResolver.openFileDescriptor(uri, "r")
        ?: throw AttachmentException("无法打开 PDF")
    descriptor.use { fd ->
        PdfRenderer(fd).use { renderer ->
            if (renderer.pageCount <= 0) throw AttachmentException("PDF 没有可读取的页面")
            return (0 until minOf(renderer.pageCount, PDF_MAX_PAGES)).map { index ->
                renderer.openPage(index).use { page ->
                    val scale = IMAGE_MAX_SIDE.toFloat() / maxOf(page.width, page.height).coerceAtLeast(1)
                    val width = (page.width * scale).toInt().coerceAtLeast(1)
                    val height = (page.height * scale).toInt().coerceAtLeast(1)
                    val bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888)
                    bitmap.eraseColor(android.graphics.Color.WHITE)
                    page.render(bitmap, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                    bitmapAttachment(bitmap, "$name#${index + 1}.jpg").also { bitmap.recycle() }
                }
            }
        }
    }
}

/** DOCX / XLSX / PPTX 都是 ZIP + XML；只抽正文节点，避免把样式和关系表混进提示词。 */
private fun officeAttachment(context: Context, uri: Uri, name: String): ChatAttachment {
    val extension = name.extension()
    val texts = mutableListOf<String>()
    context.contentResolver.openInputStream(uri)?.use { input ->
        ZipInputStream(input).use { zip ->
            while (true) {
                val entry = zip.nextEntry ?: break
                val path = entry.name.lowercase()
                val wantedEntry = when (extension) {
                    "docx" -> path == "word/document.xml"
                    "xlsx" -> path == "xl/sharedstrings.xml" || path.matches(Regex("xl/worksheets/sheet\\d+\\.xml"))
                    "pptx" -> path.matches(Regex("ppt/slides/slide\\d+\\.xml"))
                    else -> false
                }
                if (!wantedEntry) continue
                val xml = zip.readBytes().toString(Charsets.UTF_8)
                val plain = xml
                    .replace(Regex("<w:tab[^>]*/>"), "\t")
                    .replace(Regex("</w:p>|</a:p>|</row>"), "\n")
                    .replace(Regex("<[^>]+>"), "")
                    .replace("&amp;", "&")
                    .replace("&lt;", "<")
                    .replace("&gt;", ">")
                    .replace("&quot;", "\"")
                    .replace("&apos;", "'")
                    .lines().map { it.trim() }.filter { it.isNotEmpty() }.joinToString("\n")
                if (plain.isNotBlank()) texts += plain
            }
        }
    } ?: throw AttachmentException("无法读取 Office 文档")
    val content = texts.joinToString("\n").take(TEXT_MAX_BYTES)
    if (content.isBlank()) throw AttachmentException("文档里没有可读取的文字")
    return ChatAttachment(
        id = UUID.randomUUID().toString(),
        kind = ChatAttachmentKind.FILE,
        name = name,
        mimeType = "application/vnd.openxmlformats-officedocument",
        sizeBytes = content.length.toLong(),
        textContent = content,
    )
}

private fun displayName(context: Context, uri: Uri): String = runCatching {
    context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cursor ->
        if (cursor.moveToFirst()) cursor.getString(0).orEmpty() else ""
    }.orEmpty()
}.getOrDefault("")

private fun fileSize(context: Context, uri: Uri): Long = runCatching {
    context.contentResolver.query(uri, arrayOf(OpenableColumns.SIZE), null, null, null)?.use { cursor ->
        if (cursor.moveToFirst() && !cursor.isNull(0)) cursor.getLong(0) else 0L
    } ?: 0L
}.getOrDefault(0L)

private fun Bitmap.scaledTo(maxSide: Int): Bitmap {
    val side = maxOf(width, height)
    if (side <= maxSide) return this
    val scale = maxSide.toFloat() / side
    return Bitmap.createScaledBitmap(this, (width * scale).toInt().coerceAtLeast(1), (height * scale).toInt().coerceAtLeast(1), true)
}

private fun String.extension(): String = substringAfterLast('.', "").lowercase()

private val IMAGE_EXTENSIONS = setOf("jpg", "jpeg", "png", "webp", "bmp", "gif")
private val TEXT_EXTENSIONS = setOf("txt", "md", "markdown", "json", "csv", "xml", "yaml", "yml", "log", "lrc", "srt", "kt", "java", "py", "js", "ts", "html", "css")
private val TEXT_MIME_TYPES = setOf(
    "application/json",
    "application/xml",
    "application/javascript",
    "application/x-yaml",
    "application/yaml",
)
private val OFFICE_EXTENSIONS = setOf("docx", "xlsx", "pptx")
