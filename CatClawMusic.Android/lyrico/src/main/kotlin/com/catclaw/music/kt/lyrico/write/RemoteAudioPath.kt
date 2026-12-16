package com.catclaw.music.kt.lyrico.write

/**
 * 判断路径是不是远程音频（WebDAV / SMB / 流地址）。
 *
 * 远程曲没有可直接 open 的本地文件描述符：写回要先经 [RemoteAudioRewriter]
 * 下载到临时文件、改完再上传；SMB 则退回应用内曲库/缓存。
 */
internal fun isRemoteAudioPath(path: String): Boolean {
    val lower = path.lowercase()
    return lower.startsWith("http://") ||
        lower.startsWith("https://") ||
        lower.startsWith("smb://") ||
        lower.startsWith("\\\\")
}
