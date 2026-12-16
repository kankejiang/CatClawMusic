package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.library.SidecarRules
import com.catclaw.music.kt.core.model.SongSource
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
                    dao.setRemoteCoverPaths(song.id, null, null)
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
    val audioPath = when {
        remoteId.startsWith("smb://", ignoreCase = true) ->
            parseSmbUrl(remoteId)?.remotePath ?: return false
        else -> remoteId
    }.replace('\\', '/').trim('/')
    val cover = coverPath.replace('\\', '/').trim('/')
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
