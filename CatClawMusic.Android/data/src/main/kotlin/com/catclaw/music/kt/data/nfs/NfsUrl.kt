package com.catclaw.music.kt.data.nfs

import com.catclaw.music.kt.core.model.ConnectionProfile

/** `nfs://host[:port]/export/path` 解析结果 */
data class NfsTarget(
    val host: String,
    val port: Int = NfsClient.NFS_DEFAULT_PORT,
    /** 导出目录内的绝对路径（含导出目录前缀），如 `/volume1/music/a.flac` */
    val remotePath: String = "/",
) {
    val serviceKey: String get() = "$host|$port"
}

fun nfsUrlOf(profile: ConnectionProfile, path: String): String {
    val relative = path.trimStart('/')
    val port = if (profile.port > 0 && profile.port != NfsClient.NFS_DEFAULT_PORT) ":${profile.port}" else ""
    return "nfs://${profile.host}$port/$relative"
}

fun parseNfsUrl(url: String): NfsTarget? = runCatching {
    if (!url.startsWith("nfs://", ignoreCase = true)) return null
    val rest = url.substring("nfs://".length)
    val slash = rest.indexOf('/')
    val authority = if (slash < 0) rest else rest.substring(0, slash)
    val rawPath = if (slash < 0) "" else rest.substring(slash)

    val at = authority.lastIndexOf('@')
    val hostPort = if (at < 0) authority else authority.substring(at + 1)
    val colon = hostPort.lastIndexOf(':')
    val host = if (colon > 0) hostPort.substring(0, colon) else hostPort
    if (host.isEmpty()) return null
    var port = NfsClient.NFS_DEFAULT_PORT
    if (colon > 0 && colon < hostPort.length - 1) {
        val parsed = hostPort.substring(colon + 1).toIntOrNull() ?: return null
        if (parsed > 0) port = parsed
    }
    val path = normalizeNfsPath(rawPath.ifEmpty { "/" })
    NfsTarget(host = host, port = port, remotePath = path)
}.getOrNull()

internal fun normalizeNfsPath(path: String): String {
    val trimmed = path.trim().replace('\\', '/')
    if (trimmed.isEmpty() || trimmed == "/") return "/"
    val withLead = if (trimmed.startsWith("/")) trimmed else "/$trimmed"
    return withLead.trimEnd('/').ifEmpty { "/" }
}

internal fun joinNfsPath(parent: String, child: String): String {
    val p = normalizeNfsPath(parent)
    val c = child.trim('/')
    return if (p == "/") "/$c" else "$p/$c"
}