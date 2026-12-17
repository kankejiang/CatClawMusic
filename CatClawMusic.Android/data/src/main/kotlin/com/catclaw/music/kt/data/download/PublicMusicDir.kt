package com.catclaw.music.kt.data.download

import android.content.Context
import android.media.MediaScannerConnection
import android.os.Build
import android.os.Environment
import com.catclaw.music.kt.data.permission.StorageAccess
import java.io.File

/**
 * 下载文件落盘位置：公共目录 `/storage/emulated/0/CatClawMusic/Music`。
 *
 * 与用户约定一致：**不写应用私有目录**，卸载重装后文件仍在。
 * Android 11+ 需要「所有文件访问权限」（`MANAGE_EXTERNAL_STORAGE`），
 * 未授权时目录不可写，下载会失败并由设置页引导授权。
 *
 * Android 10 没有所有文件访问，且 targetSdk 37 下分区存储不能直接写公共目录；
 * 此时降级到应用专属外部目录，保证「下载音乐」仍能把文件落盘并正常播放。
 */
object PublicMusicDir {

    private const val FOLDER = "CatClawMusic/Music"

    fun dir(): File {
        val root = Environment.getExternalStorageDirectory() ?: File("/storage/emulated/0")
        return File(root, FOLDER)
    }

    fun ensure(context: Context): File {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) {
            val base = context.getExternalFilesDir(Environment.DIRECTORY_MUSIC)
                ?: File(context.filesDir, "Music")
            return File(base, "CatClawMusic").also { it.mkdirs() }
        }
        val file = dir()
        if (!file.exists()) file.mkdirs()
        return file
    }

    /** 是否有权写公共目录；Android 11+ 只看「所有文件访问」。 */
    fun canWrite(context: Context): Boolean = if (StorageAccess.canUseAllFilesAccess()) {
        StorageAccess.hasAllFilesAccess()
    } else {
        ensure(context).let { it.isDirectory && it.canWrite() }
    }

    fun scan(context: Context, file: File) {
        runCatching {
            MediaScannerConnection.scanFile(context, arrayOf(file.absolutePath), null, null)
        }
    }
}
