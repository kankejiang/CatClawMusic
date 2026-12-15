package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import java.net.URLDecoder

/**
 * 同步对里本机目录的编码与读取。
 *
 * 用换行分隔是刻意的：Android 文件路径里几乎不可能出现换行，
 * 又不需要引入 JSON 依赖，SQLite 里也直接可读。旧版本只存了一个
 * `LocalRootUri`，读取时自动回退，升级不会丢已配置的目录。
 */
private const val ROOT_SEPARATOR = "\n"

/**
 * 这个同步对的本机来源是「音乐库」（[SyncPairEntity.SOURCE_LIBRARY]）还是手选的「本机文件夹」。
 * 二者互斥：音乐库模式下 [rootPaths] 不参与同步。
 */
val SyncPairEntity.isLibrarySource: Boolean
    get() = sourceMode == SyncPairEntity.SOURCE_LIBRARY

fun SyncPairEntity.rootPaths(): List<String> {
    val decoded = localRoots.split(ROOT_SEPARATOR)
        .map { it.trim() }
        .filter { it.isNotEmpty() }
    val roots = if (decoded.isNotEmpty()) decoded else listOf(localRootUri.trim())
    return roots.filter { it.isNotEmpty() }.distinct()
}

fun SyncPairEntity.withRootPaths(roots: List<String>): SyncPairEntity {
    val clean = roots.map { it.trim() }.filter { it.isNotEmpty() }.distinct()
    return copy(
        localRootUri = clean.firstOrNull().orEmpty(),
        localRoots = clean.joinToString(ROOT_SEPARATOR),
    )
}

/** 本机目录在界面上的短名字，例如 `/storage/emulated/0/Music` → `Music`。 */
fun rootDisplayName(root: String): String {
    if (root.isBlank()) return ""
    val withoutSlash = root.trimEnd('/', '\\')
    val raw = withoutSlash.substringAfterLast('/').substringAfterLast('\\')
    val decoded = runCatching {
        URLDecoder.decode(raw.replace("+", "%2B"), "UTF-8")
    }.getOrDefault(raw)
    return decoded.substringAfterLast(':').substringAfterLast('/').trim()
}

/**
 * 多个本机目录放到 NAS 子目录时的目录名。
 *
 * 同名目录按顺序加 ` (2)`、` (3)`，保证每个挂载点的基线前缀唯一；
 * 名字里不能带路径分隔符，否则会把 NAS 目录层级拉深。
 */
fun uniqueSubfolderNames(roots: List<String>): List<String> {
    val used = HashSet<String>()
    return roots.mapIndexed { index, root ->
        val raw = rootDisplayName(root)
            .replace('/', '_')
            .replace('\\', '_')
            .replace('\n', ' ')
            .replace('\r', ' ')
            .trim()
            .ifBlank { "Folder ${index + 1}" }
        var candidate = raw
        var suffix = 2
        while (!used.add(candidate)) {
            candidate = "$raw ($suffix)"
            suffix++
        }
        candidate
    }
}

/** 把子目录拼到 WebDAV 根路径上，始终返回以 `/` 开头的规范路径。 */
fun joinRemotePath(base: String, child: String): String {
    val cleanBase = base.trim().trim('/')
    val cleanChild = child.trim().trim('/')
    return when {
        cleanBase.isEmpty() && cleanChild.isEmpty() -> "/"
        cleanBase.isEmpty() -> "/$cleanChild"
        cleanChild.isEmpty() -> "/$cleanBase"
        else -> "/$cleanBase/$cleanChild"
    }
}
