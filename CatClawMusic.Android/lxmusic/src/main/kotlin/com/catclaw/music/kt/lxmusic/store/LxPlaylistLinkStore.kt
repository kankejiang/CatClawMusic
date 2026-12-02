package com.catclaw.music.kt.lxmusic.store

import javax.inject.Inject
import javax.inject.Singleton

/** LX 导入歌单的来源标记。 */
@Singleton
class LxPlaylistLinkStore @Inject constructor(
    private val dao: LxPlaylistLinkDao,
) {
    suspend fun put(localPlaylistId: Int, source: String, externalId: String, title: String, coverUrl: String?) {
        dao.put(
            LxPlaylistLinkEntity(
                localPlaylistId = localPlaylistId,
                source = source,
                externalId = externalId,
                title = title,
                coverUrl = coverUrl,
                importedAt = System.currentTimeMillis(),
            ),
        )
    }

    suspend fun all(): List<LxPlaylistLinkEntity> = dao.all()

    suspend fun byLocalId(localPlaylistId: Int): LxPlaylistLinkEntity? = dao.byLocalId(localPlaylistId)

    suspend fun delete(localPlaylistId: Int) = dao.delete(localPlaylistId)
}
