package com.catclaw.music.kt.ui.screen

import com.catclaw.music.kt.data.sync.NetworkSyncRepository
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.launch

/**
 * 「音乐库新增歌曲时同步」的触发源。
 *
 * 在 Application 级协程里观察曲库本地歌曲 Id 集合（走 Repository，不直接依赖 DAO）：
 * - 首次发射只用来建基线，不触发（否则每次冷启动都同步一遍）；
 * - 之后只要出现新 Id（扫描/导入/下载入库），就通知 [NetworkSyncScheduler.syncOnNewLibrarySongs]。
 *
 * 只观察 DB 变化，不关心新歌从哪来；删除歌曲（如「释放手机存储空间」删除本机文件）
 * 只会让集合变小，不会误触发。
 */
@Singleton
class LibraryNewSongWatcher @Inject constructor(
    private val repository: NetworkSyncRepository,
    private val scheduler: NetworkSyncScheduler,
) {

    @Volatile
    private var knownIds: Set<Int>? = null

    fun start(scope: CoroutineScope) {
        scope.launch {
            repository.observeLocalSongIds()
                .catch { /* 读库瞬时失败：忽略，下一次变更还会重新发射 */ }
                .collect { ids ->
                    val previous = knownIds
                    knownIds = ids
                    if (previous == null) return@collect
                    if (ids.any { it !in previous }) {
                        runCatching { scheduler.syncOnNewLibrarySongs() }
                    }
                }
        }
    }
}
