package com.catclaw.music.kt.data.sftp

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.net.UrlCredentials
import com.catclaw.music.kt.data.smb.percentEncode

const val SFTP_DEFAULT_PORT = 22

/** `sftp://[user[:pass]@]host[:port]/path` 解析结果 */
data class SftpTarget(
    val host: String,
    val port: Int = SFTP_DEFAULT_PORT,
    val user: String = "",
    val password: String = "",
    /** 配置的起始目录；空或 `/` 表示从用户 home 开始 */
    val remotePath: String = "/",
) {
    val serviceKey: String get() = "$host|$port|$user"
}

fun sftpUrlOf(profile: ConnectionProfile, path: String): String {
    val relative = path.trimStart('/')
    val port = if (profile.port > 0 && profile.port != SFTP_DEFAULT_PORT) ":${profile.port}" else ""
    val userInfo = if (profile.userName.isEmpty()) "" else
        percentEncode(profile.userName) + ":" + percentEncode(profile.password) + "@"
    return "sftp://$userInfo${profile.host}$port/$relative"
}

fun parseSftpUrl(url: String): SftpTarget? = runCatching {
    if (!url.startsWith("sftp://", ignoreCase = true)) return null
    val rest = url.substring("sftp://".length)
    val slash = rest.indexOf('/')
    val authority = if (slash < 0) rest else rest.substring(0, slash)
    val rawPath = if (slash < 0) "" else rest.substring(slash)

    val at = authority.lastIndexOf('@')
    val userInfo = if (at < 0) "" else authority.substring(0, at)
    val hostPort = if (at < 0) authority else authority.substring(at + 1)
    val colon = hostPort.lastIndexOf(':')
    val host = if (colon > 0) hostPort.substring(0, colon) else hostPort
    if (host.isEmpty()) return null
    var port = SFTP_DEFAULT_PORT
    if (colon > 0 && colon < hostPort.length - 1) {
        val parsed = hostPort.substring(colon + 1).toIntOrNull() ?: return null
        if (parsed > 0) port = parsed
    }

    val decodedUser = UrlCredentials.percentDecode(userInfo)
    val sep = decodedUser.indexOf(':')
    val user = if (sep > 0) decodedUser.substring(0, sep) else decodedUser
    val password = if (sep > 0) decodedUser.substring(sep + 1) else ""

    val path = rawPath.ifEmpty { "/" }.let { if (it.startsWith("/")) it else "/$it" }
    SftpTarget(host = host, port = port, user = user, password = password, remotePath = path)
}.getOrNull()

internal fun joinSftpPath(parent: String, child: String): String =
    parent.trimEnd('/') + "/" + child.trimStart('/')