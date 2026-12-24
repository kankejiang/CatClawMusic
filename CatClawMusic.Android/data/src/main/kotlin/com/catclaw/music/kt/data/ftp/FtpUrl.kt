package com.catclaw.music.kt.data.ftp

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.net.UrlCredentials
import com.catclaw.music.kt.data.smb.percentEncode

const val FTP_DEFAULT_PORT = 21

/** `ftp://` / `ftps://`（显式 AUTH TLS）地址解析结果 */
data class FtpTarget(
    val host: String,
    val port: Int = FTP_DEFAULT_PORT,
    val user: String = "",
    val password: String = "",
    val useTls: Boolean = false,
    /** FTP 会话里的绝对路径，以 `/` 开头 */
    val remotePath: String = "/",
) {
    val serviceKey: String get() = "$host|$port|$user|$useTls"
}

/**
 * 由连接配置 + 文件绝对路径拼出 ftp(s):// 地址：凭据按 SMB 同一套形态嵌在 userinfo 里
 * （代理侧只拿得到这一条 URL，没地方另存密码）。
 */
fun ftpUrlOf(profile: ConnectionProfile, path: String): String {
    val scheme = if (profile.useHttps) "ftps" else "ftp"
    val relative = path.trimStart('/')
    val port = if (profile.port > 0 && profile.port != FTP_DEFAULT_PORT) ":${profile.port}" else ""
    val userInfo = if (profile.userName.isEmpty()) "" else
        percentEncode(profile.userName) + ":" + percentEncode(profile.password) + "@"
    return "$scheme://$userInfo${profile.host}$port/$relative"
}

fun parseFtpUrl(url: String): FtpTarget? = runCatching {
    val lower = url.lowercase()
    val useTls: Boolean
    val schemeLen: Int
    when {
        lower.startsWith("ftps://") -> { useTls = true; schemeLen = 7 }
        lower.startsWith("ftp://") -> { useTls = false; schemeLen = 6 }
        else -> return null
    }
    val rest = url.substring(schemeLen)
    val slash = rest.indexOf('/')
    val authority = if (slash < 0) rest else rest.substring(0, slash)
    val rawPath = if (slash < 0) "" else rest.substring(slash)

    val at = authority.lastIndexOf('@')
    val userInfo = if (at < 0) "" else authority.substring(0, at)
    val hostPort = if (at < 0) authority else authority.substring(at + 1)
    val colon = hostPort.lastIndexOf(':')
    val host = if (colon > 0) hostPort.substring(0, colon) else hostPort
    if (host.isEmpty()) return null
    var port = FTP_DEFAULT_PORT
    if (colon > 0 && colon < hostPort.length - 1) {
        val parsed = hostPort.substring(colon + 1).toIntOrNull() ?: return null
        if (parsed > 0) port = parsed
    }

    val decodedUser = UrlCredentials.percentDecode(userInfo)
    val sep = decodedUser.indexOf(':')
    val user = if (sep > 0) decodedUser.substring(0, sep) else decodedUser
    val password = if (sep > 0) decodedUser.substring(sep + 1) else ""

    val path = rawPath.ifEmpty { "/" }.let { if (it.startsWith("/")) it else "/$it" }
    FtpTarget(host = host, port = port, user = user, password = password, useTls = useTls, remotePath = path)
}.getOrNull()

/** 拼远端绝对路径（FTP 用 `/` 分隔） */
internal fun joinFtpPath(parent: String, child: String): String =
    parent.trimEnd('/') + "/" + child.trimStart('/')

internal fun ftpParentOf(path: String): String {
    val clean = path.trimEnd('/')
    val slash = clean.lastIndexOf('/')
    return if (slash <= 0) "/" else clean.substring(0, slash)
}