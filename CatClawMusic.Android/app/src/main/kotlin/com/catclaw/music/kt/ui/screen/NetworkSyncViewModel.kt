package com.catclaw.music.kt.ui.screen

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.sync.NetworkSyncRepository
import com.catclaw.music.kt.data.sync.RemoteFolder
import com.catclaw.music.kt.data.sync.SyncDeletePolicy
import com.catclaw.music.kt.data.sync.SyncDirection
import com.catclaw.music.kt.data.sync.SyncReport
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

/**
 * 网络同步设置的唯一状态源。
 *
 * 只依赖 Repository 和 WorkManager 调度器；不直接碰 DAO / 网络客户端。
 * 真正的文件搬运在 [NetworkSyncRepository] 后面的引擎里。
 */
@HiltViewModel
class NetworkSyncViewModel @Inject constructor(
    private val repository: NetworkSyncRepository,
    private val scheduler: NetworkSyncScheduler,
) : ViewModel() {

    data class SyncUiState(
        val running: Boolean = false,
        val message: String? = null,
        val error: String? = null,
    )

    private val _syncState = MutableStateFlow(SyncUiState())
    val syncState: StateFlow<SyncUiState> = _syncState.asStateFlow()

    val webDavProfiles: StateFlow<List<ConnectionProfile>> = repository.observeWebDavProfiles()
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    val pairs: StateFlow<List<SyncPairEntity>> = repository.observePairs()
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    init {
        // 打开设置页时把已有同步对重新登记一遍：设备重启 / 应用升级后 WorkManager 任务会丢。
        viewModelScope.launch {
            pairs.collect { list ->
                list.forEach { pair ->
                    if (pair.autoEnabled) scheduler.schedule(pair) else scheduler.cancel(pair.id)
                }
            }
        }
    }

    suspend fun remoteFolders(profile: ConnectionProfile, path: String): Result<List<RemoteFolder>> =
        runCatching { repository.remoteFolders(profile, path) }

    fun save(pair: SyncPairEntity, onSaved: () -> Unit = {}) {
        viewModelScope.launch {
            val saved = repository.save(pair)
            if (saved.autoEnabled) scheduler.schedule(saved) else scheduler.cancel(saved.id)
            onSaved()
        }
    }

    fun setAutoEnabled(pair: SyncPairEntity, enabled: Boolean) {
        viewModelScope.launch {
            val saved = repository.setAuto(pair, enabled)
            if (saved.autoEnabled) scheduler.schedule(saved) else scheduler.cancel(saved.id)
        }
    }

    fun delete(pair: SyncPairEntity, onDeleted: () -> Unit = {}) {
        viewModelScope.launch {
            repository.delete(pair)
            scheduler.cancel(pair.id)
            onDeleted()
        }
    }

    /**
     * 手动同步：用户可在弹窗里覆盖方向与删除策略。
     * 自动同步不调用这里，由 WorkManager 按「权威源」单方向执行。
     */
    fun sync(
        pair: SyncPairEntity,
        direction: SyncDirection? = null,
        deletePolicy: SyncDeletePolicy = SyncDeletePolicy.MIRROR,
        onDone: (SyncReport?) -> Unit = {},
    ) {
        if (_syncState.value.running) return
        _syncState.value = SyncUiState(running = true)
        viewModelScope.launch {
            val report = runCatching {
                repository.sync(pair.id, direction, deletePolicy)
            }
            _syncState.value = report.fold(
                onSuccess = { SyncUiState(message = it.summary) },
                onFailure = { SyncUiState(error = it.message ?: it.javaClass.simpleName) },
            )
            onDone(report.getOrNull())
        }
    }
}
