package com.catclaw.music.kt.data.lyrics

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Path
import android.widget.TextView

/**
 * 逐字填充歌词层。
 *
 * 普通 TextView 只有一个 clipBounds，长歌词换成两行后会把两行按同一个横向百分比一起染色。
 * 这里按 Layout 的每一行分别建矩形裁切：先填满第一行，再按字符进度填第二行。
 */
internal class KaraokeTextView(context: Context) : TextView(context) {

    var fillProgress: Float = 0f
        set(value) {
            field = value.coerceIn(0f, 1f)
            invalidate()
        }

    var fillColor: Int = Color.WHITE

    override fun onDraw(canvas: Canvas) {
        val layout = layout ?: return
        val textLength = text.length
        if (textLength <= 0) return
        val filledChars = fillProgress * textLength
        val path = Path()
        for (line in 0 until layout.lineCount) {
            val start = layout.getLineStart(line)
            val end = layout.getLineEnd(line)
            val lineChars = (end - start).coerceAtLeast(1)
            val lineFilled = (filledChars - start).coerceIn(0f, lineChars.toFloat())
            if (lineFilled <= 0f) continue
            val left = layout.getLineLeft(line)
            val right = layout.getLineRight(line)
            if (right <= left) continue
            val width = (right - left) * (lineFilled / lineChars)
            path.addRect(
                left,
                layout.getLineTop(line).toFloat(),
                left + width,
                layout.getLineBottom(line).toFloat(),
                Path.Direction.CW,
            )
        }
        if (path.isEmpty) return

        val paint = layout.paint
        val oldColor = paint.color
        paint.color = fillColor
        canvas.save()
        canvas.clipPath(path)
        layout.draw(canvas)
        canvas.restore()
        paint.color = oldColor
    }
}
