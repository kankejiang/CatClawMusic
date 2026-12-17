package com.catclaw.music.kt.data.permission

import android.os.Build
import android.os.Environment

/**
 * 公共存储访问的版本边界。
 *
 * Android 11+ 走「所有文件访问」直接路径；Android 10 没有这个权限，相关入口必须
 * 显示降级提示，不能调用 API 30 才有的 Environment.isExternalStorageManager / 系统设置。
 */
object StorageAccess {

    /** 当前系统是否提供「所有文件访问」。 */
    fun canUseAllFilesAccess(): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R

    fun hasAllFilesAccess(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return false
        return runCatching { Environment.isExternalStorageManager() }.getOrDefault(false)
    }
}
