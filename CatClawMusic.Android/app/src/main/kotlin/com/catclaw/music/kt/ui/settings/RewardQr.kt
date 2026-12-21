package com.catclaw.music.kt.ui.settings

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import androidx.annotation.DrawableRes
import androidx.annotation.StringRes
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.diagnostic.AppLog
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 打赏弹窗里的两种收款码；图片资源保持用户提供的原图。 */
internal enum class RewardQr(
    @StringRes val labelRes: Int,
    @StringRes val contentDescriptionRes: Int,
    @DrawableRes val imageRes: Int,
    val filePrefix: String,
    val mimeType: String,
    val extension: String,
) {
    WeChat(
        labelRes = R.string.reward_wechat,
        contentDescriptionRes = R.string.reward_qr_wechat_desc,
        imageRes = R.drawable.reward_wechat,
        filePrefix = "WeChat",
        mimeType = "image/png",
        extension = "png",
    ),
    Alipay(
        labelRes = R.string.reward_alipay,
        contentDescriptionRes = R.string.reward_qr_alipay_desc,
        imageRes = R.drawable.reward_alipay,
        filePrefix = "Alipay",
        mimeType = "image/jpeg",
        extension = "jpg",
    ),
}

private const val TAG = "CatClawReward"

/**
 * 把选中的收款码原图保存到系统相册 `Pictures/CatClaw`。
 *
 * Android 10+ 写自己的 MediaStore 图片不需要存储权限；插入期间用 IS_PENDING 标记，
 * 写完再发布，避免相册扫到半截文件。保存失败时删除未完成的记录。
 */
internal suspend fun saveRewardQr(context: Context, qr: RewardQr): Boolean = withContext(Dispatchers.IO) {
    val resolver = context.contentResolver
    val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(Date())
    val values = ContentValues().apply {
        put(MediaStore.MediaColumns.DISPLAY_NAME, "CatClaw_Reward_${qr.filePrefix}_$stamp.${qr.extension}")
        put(MediaStore.MediaColumns.MIME_TYPE, qr.mimeType)
        put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/CatClaw")
        put(MediaStore.MediaColumns.IS_PENDING, 1)
    }
    var uri: Uri? = null
    try {
        val inserted = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values)
            ?: error("MediaStore insert returned null")
        uri = inserted
        resolver.openOutputStream(inserted)?.use { out ->
            context.resources.openRawResource(qr.imageRes).use { input -> input.copyTo(out) }
        } ?: error("MediaStore openOutputStream returned null")
        resolver.update(
            inserted,
            ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) },
            null,
            null,
        )
        true
    } catch (t: Throwable) {
        AppLog.w(TAG, "save reward QR failed: ${t.javaClass.simpleName}: ${t.message}")
        uri?.let { failed -> runCatching { resolver.delete(failed, null, null) } }
        false
    }
}
