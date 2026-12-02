package com.catclaw.music.kt.lxmusic.store

import java.util.concurrent.ConcurrentHashMap

/**
 * [LxSongMetaDao] 之上的薄封装。
 *
 * 内存里再留一份最近使用的 JSON：同一次浏览里反复播放/取词不再读盘。
 */
class LxSongMetaStore(private val dao: LxSongMetaDao) {

    private val memory = ConcurrentHashMap<String, String>()

    suspend fun get(remoteId: String): String? =
        memory[remoteId] ?: dao.get(remoteId)?.also { memory[remoteId] = it }

    suspend fun put(remoteId: String, rawJson: String) {
        memory[remoteId] = rawJson
        dao.put(LxSongMetaEntity(remoteId, rawJson, System.currentTimeMillis()))
    }

    suspend fun trim(beforeMs: Long) {
        dao.deleteOlderThan(beforeMs)
        memory.clear()
    }
}
