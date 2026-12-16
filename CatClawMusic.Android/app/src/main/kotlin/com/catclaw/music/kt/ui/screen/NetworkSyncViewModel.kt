package com.catclaw.music.kt.ui.screen

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.sync.ConflictResolver
import com.catclaw.music.kt.data.sync.NetworkSyncRepository
import com.catclaw.music.kt.data.sync.RemoteFolder
import com.catclaw.music.kt.data.sync.SyncConflict
import com.catclaw.music.kt.data.sync.SyncConflictChoice
import com.catclaw.music.kt.data.sync.SyncConflictDecision
import com.catclaw.music.kt.data.sync.SyncDeletePolicy
import com.catclaw.music.kt.data.sync.SyncDirection
import com.catclaw.music.kt.data.sync.SyncPhase
import com.catclaw.music.kt.data.sync.SyncProgress
import com.catclaw.music.kt.data.sync.SyncReport
import dagger.hilt.android.lifecycle.HiltViewModel
import java.util.concurrent.CancellationException
import javax.inject.Inject
import kotlin.coroutines.coroutineContext
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** 手动同步时同名文件的默认处理方式。 */
enum class SyncConflictPolicy {
    ASK,
    OVERWRITE,
    KEEP,
    SKIP,
}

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
        val progress: SyncProgress? = null,
        val cancelling: Boolean = false,
        /** 非空时同步引擎挂起，等用户点「覆盖 / 保留 / 跳过」。 */
        val conflict: SyncConflict? = null,
        val message: String? = null,
        val error: String? = null,
    )

    private val _syncState = MutableStateFlow(SyncUiState())
    val syncState: StateFlow<SyncUiState> = _syncState.asStateFlow()

    private var syncJob: Job? = null

    @Volatile
    private var conflictWaiter: CompletableDeferred<SyncConflictDecision>? = null

    val webDavProfiles: StateFlow<List<ConnectionProfile>> = repository.observeWebDavProfiles()
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    val pairs: StateFlow<List<SyncPairEntity>> = repository.observePairs()
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    /** 音乐库里的本地歌曲数（「音乐库」同步来源展示用）。 */
    val localSongCount: StateFlow<Int> = repository.observeLocalSongCount()
        .stateIn(viewModelScope, SharingStarted.Eagerly, 0)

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

    fun save(pair: SyncPairEntity, onSaved: (SyncPairEntity) -> Unit = {}) {
        viewModelScope.launch {
            val saved = repository.save(pair)
            if (saved.autoEnabled) scheduler.schedule(saved) else scheduler.cancel(saved.id)
            onSaved(saved)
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

    suspend fun released(pairId: Long): List<com.catclaw.music.kt.data.db.sync.SyncReleasedFileEntity> =
        repository.released(pairId)

    /**
     * 手动同步：用户可在弹窗里覆盖方向、删除策略和同名文件处理方式。
     * 自动同步不调用这里，由 WorkManager 按「权威源」单方向执行。
     */
    fun sync(
        pair: SyncPairEntity,
        direction: SyncDirection? = null,
        deletePolicy: SyncDeletePolicy = SyncDeletePolicy.KEEP,
        conflictPolicy: SyncConflictPolicy = SyncConflictPolicy.ASK,
        onDone: (SyncReport?) -> Unit = {},
    ) {
        if (_syncState.value.running) return
        _syncState.value = SyncUiState(
            running = true,
            progress = SyncProgress(phase = SyncPhase.PREPARING),
        )
        val resolver: ConflictResolver? = when (conflictPolicy) {
            // 每次询问：引擎遇到同名冲突会挂起，等下面 awaitConflict 收到用户选择。
            SyncConflictPolicy.ASK -> { conflict -> awaitConflict(conflict) }
            // 空 resolver 就是旧行为：权威源直接覆盖。
            SyncConflictPolicy.OVERWRITE -> null
            SyncConflictPolicy.KEEP -> { _ -> SyncConflictDecision(SyncConflictChoice.KEEP_TARGET) }
            SyncConflictPolicy.SKIP -> { _ -> SyncConflictDecision(SyncConflictChoice.SKIP) }
        }
        syncJob = viewModelScope.launch {
            val thisJob = coroutineContext[Job]
            try {
                val report = repository.sync(
                    pairId = pair.id,
                    direction = direction,
                    deletePolicy = deletePolicy,
                    conflictResolver = resolver,
                    onProgress = { progress ->
                        _syncState.update { it.copy(running = true, progress = progress) }
                    },
                )
                val message = if (report.warnings.isEmpty()) {
                    report.summary
                } else {
                    // 合并模式下多个本机文件夹重名时只提示第一条，剩下的写在报告里。
                    report.summary + "；" + report.warnings.first()
                }
                _syncState.value = SyncUiState(message = message)
                onDone(report)
            } catch (e: CancellationException) {
                _syncState.value = SyncUiState(message = "同步已取消")
                onDone(null)
            } catch (e: Throwable) {
                _syncState.value = SyncUiState(error = e.message ?: e.javaClass.simpleName)
                onDone(null)
            } finally {
                // 完成和下一次启动几乎同一帧时，旧任务的 finally 不能把新任务引用清掉。
                if (syncJob === thisJob) {
                    conflictWaiter = null
                    syncJob = null
                }
            }
        }
    }

    /** 用户在冲突弹层里点了「覆盖 / 保留 / 跳过」。 */
    fun resolveConflict(choice: SyncConflictChoice, applyToAll: Boolean) {
        conflictWaiter?.complete(SyncConflictDecision(choice = choice, applyToAll = applyToAll))
    }

    /** 手动同步进行中点「取消同步」：当前文件可能写完，已完成的基线不会保存。 */
    fun cancelSync() {
        if (!_syncState.value.running) return
        _syncState.update { it.copy(cancelling = true) }
        syncJob?.cancel()
    }

    /** 打开新的手动同步弹窗前清掉上一次的完成/错误提示。 */
    fun clearSyncState() {
        if (_syncState.value.running) return
        _syncState.value = SyncUiState()
    }

    private suspend fun awaitConflict(conflict: SyncConflict): SyncConflictDecision {
        val waiter = CompletableDeferred<SyncConflictDecision>()
        conflictWaiter = waiter
        _syncState.update { it.copy(conflict = conflict) }
        return try {
            waiter.await()
        } finally {
            _syncState.update { it.copy(conflict = null) }
        }
    }
}
