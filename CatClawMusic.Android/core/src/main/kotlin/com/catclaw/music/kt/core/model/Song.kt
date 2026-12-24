package com.catclaw.music.kt.core.model

/**
 * 对应 C# Core/Models/Song.cs 的可移植子集。
 * Duration 契约与 MAUI 一致为「秒」；FilePath 对 SAF 歌曲存 content:// URI 字符串。
 */
data class Song(
    val id: Int,
    val title: String,
    val artist: String = "",
    val album: String = "",
    val durationSeconds: Int = 0,
    val filePath: String,
    val fileSizeBytes: Long = 0,
    val bitrateKbps: Int = 0,
    val trackNumber: Int = 0,
    val year: Int = 0,
    val genre: String? = null,
    val coverArtPath: String? = null,
    val lyricsPath: String? = null,
    val source: SongSource = SongSource.Local,
    val protocol: ProtocolType = ProtocolType.WebDAV,
    val remoteId: String? = null,
    val remoteCoverPath: String? = null,
    val mediaStoreId: Long = 0,
) {
    val isRemote: Boolean get() = source != SongSource.Local || filePath.startsWith("http", ignoreCase = true)
}

/**
 * 顺序（ordinal）就是 DB 里 Source 列的整数，必须与 C# `SongSource` 逐位对齐：
 * Navidrome/Subsonic 曲目在 C# 侧也记成 WebDAV，靠 [ProtocolType] 区分，所以这里不能自己加值。
 * 由 SourceOrdinalParityTest 守住。
 */
enum class SongSource { Local, WebDAV, SMB, Cache }

/**
 * 与 C# `ProtocolType` 对齐：远程协议。**只能往后追加**（ordinal 就是 DB 的 Protocol 列），
 * 加值要同时改 C# `CatClawMusic.Core/Models/Song.cs`，否则 SourceOrdinalParityTest 会拦。
 *
 * 媒体服务器协议（Dlna 除外）与文件夹流协议见 [isMediaServer] / [isStreamFolder]。
 *
 * DLNA / NFS / FTP / SFTP 追加在 6..9：DLNA 是局域网媒体服务器（无账号、曲目自带标题），
 * 其余三个是文件夹型协议，和 SMB 一样经本地 HTTP 代理取流，入库时 Source 仍记 WebDAV(1)。
 */
enum class ProtocolType { WebDAV, Navidrome, SMB, Emby, Jellyfin, Plex, Dlna, Nfs, Ftp, Sftp }

/**
 * 媒体服务器协议：曲库清单自带时长/歌手/专辑/封面，没有可回填的内嵌元数据，
 * 也不支持写回。判据集中在这里，别在各处再列一遍协议名。
 */
val ProtocolType.isMediaServer: Boolean
    get() = when (this) {
        ProtocolType.Navidrome, ProtocolType.Emby, ProtocolType.Jellyfin, ProtocolType.Plex, ProtocolType.Dlna -> true
        ProtocolType.WebDAV, ProtocolType.SMB, ProtocolType.Nfs, ProtocolType.Ftp, ProtocolType.Sftp -> false
    }

/** 文件夹型流协议：没有可直连的 http 流，要经本地 HTTP 代理取流（与 SMB 同一套代理架构） */
val ProtocolType.isStreamFolder: Boolean
    get() = when (this) {
        ProtocolType.Nfs, ProtocolType.Ftp, ProtocolType.Sftp, ProtocolType.SMB -> true
        else -> false
    }
