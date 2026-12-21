package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.library.SidecarRules
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.core.net.UrlCredentials
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.smb.parseSmbUrl
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 修正旧 WebDAV/SMB 导入器留下的「整个目录共用一张逐曲封面」。
 *
 * 旧逻辑把目录里**所有**图片按父目录 associateBy 当作通用封面，同一目录有几张
 * `歌手 - 歌名.jpg` 时只剩最后一张，没被同名匹配的歌曲全都拿到了它。新导入已只认
 * `cover.jpg`/`folder.jpg` 等通用名；这里在启动时把旧库中显然错配的记录清空，
 * 让界面回退到音频内嵌封面，用户下次重新导入时再写回正确的同名侧车。
 *
 * 判定保守：只有「封面与音频在同一目录、封面是逐曲图片名、去掉扩展名后与音频名不同」
 * 才清；正确同名侧车和 cover/folder 等通用目录封面都不会被碰。
 * 已落盘的应用内封面（封面匹配 / 补全封面得到的 filesDir 图片）必须保留，只清除
 * 旧的错误远端路径；否则升级后第一次重启会把用户后来补好的封面一并抹掉。
 */
@Singleton
class RemoteCoverPathRepair @Inject constructor(
    private val dao: LibraryDao,
) {
    suspend fun repairLegacyMisassigned(): Int = withContext(Dispatchers.IO) {
        var changed = 0
        for (source in listOf(SongSource.WebDAV.ordinal, SongSource.SMB.ordinal)) {
            for (song in dao.remoteCoverCandidates(source)) {
                if (isLegacyMisassignedSidecarCover(song.remoteId, song.remoteCoverPath)) {
                    // 只有封面列本身仍指向那张错误的远端侧车图时才清掉它；
                    // 若 CoverArtPath 已是应用内落盘图片（或其它有效本地图），保留它，仅清 RemoteCoverPath。
                    val keepCover = !coverArtPointsToRemoteCover(song.coverArtPath, song.remoteCoverPath)
                    dao.setRemoteCoverPaths(song.id, if (keepCover) song.coverArtPath else null, null)
                    changed++
                }
            }
        }
        changed
    }
}

/** 纯函数方便单测：当前库里这条 `RemoteCoverPath` 是不是旧导入器的错配侧车封面。 */
internal fun isLegacyMisassignedSidecarCover(remoteId: String?, coverPath: String?): Boolean {
    if (remoteId.isNullOrBlank() || coverPath.isNullOrBlank()) return false
    val audioRaw = when {
        remoteId.startsWith("smb://", ignoreCase = true) ->
            parseSmbUrl(remoteId)?.remotePath ?: return false
        else -> remoteId
    }
    fun normalize(raw: String): String =
        UrlCredentials.percentDecode(raw.replace('\\', '/')).trim('/')
    val audioPath = normalize(audioRaw)
    val cover = normalize(coverPath)
    val audioName = audioPath.substringAfterLast('/')
    val coverName = cover.substringAfterLast('/')
    if (audioName.isBlank() || coverName.isBlank()) return false
    if (!SidecarRules.isImageSidecar(coverName)) return false
    if (SidecarRules.isDirectoryCoverName(coverName)) return false
    if (!audioPath.substringBeforeLast('/', "").equals(cover.substringBeforeLast('/', ""), ignoreCase = true)) {
        return false
    }
    val audioStem = audioName.substringBeforeLast('.', audioName).lowercase()
    val coverStem = coverName.substringBeforeLast('.', coverName).lowercase()
    return audioStem != coverStem
}

/**
 * CoverArtPath 是否就是 RemoteCoverPath 对应的那张远端侧车图。
 *
 * 旧版 WebDAV 导入把远端路径存进 RemoteCoverPath、把可访问 URL 存进 CoverArtPath；
 * 若用户后来用封面匹配/补全把 CoverArtPath 改成了 filesDir 下的应用内图片，就不能再清它。
 * 这里只把「空值 / 指向同一远端侧车图的 URL」视为可清；本地路径与其它有效图都保留。
 */
internal fun coverArtPointsToRemoteCover(coverArtPath: String?, remoteCoverPath: String?): Boolean {
    if (coverArtPath.isNullOrBlank()) return true
    if (remoteCoverPath.isNullOrBlank()) return false
    val cover = coverArtPath.substringBefore('#').substringBefore('?')
    if (!cover.startsWith("http://", ignoreCase = true) && !cover.startsWith("https://", ignoreCase = true)) {
        return false
    }
    val decodedCover = UrlCredentials.percentDecode(cover).replace('\\', '/').trimEnd('/')
    val decodedRemote = UrlCredentials.percentDecode(remoteCoverPath).replace('\\', '/').trim('/')
    if (decodedRemote.isEmpty()) return false
    return decodedCover == decodedRemote || decodedCover.endsWith("/$decodedRemote")
}
