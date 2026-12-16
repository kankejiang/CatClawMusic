package com.catclaw.music.kt.ui.screen

import android.content.Context
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import androidx.work.workDataOf
import com.catclaw.music.kt.data.db.sync.NetworkSyncDao
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.sync.NetworkSyncRunner
import com.catclaw.music.kt.data.sync.SyncConflictChoice
import com.catclaw.music.kt.data.sync.SyncConflictDecision
import dagger.hilt.EntryPoint
import dagger.hilt.InstallIn
import dagger.hilt.android.EntryPointAccessors
import dagger.hilt.android.qualifiers.ApplicationContext
import dagger.hilt.components.SingletonComponent
import java.util.concurrent.TimeUnit
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.CancellationException

/**
 * 自动同步调度。
 *
 * 方案只按「新歌入库后 / 每天 / 每周 / 每月」调度，不再每小时强制扫描。
 * 只负责排队，真正的传输仍走 [NetworkSyncRunner]，与手动同步完全同一条路径。
 */
@Singleton
class NetworkSyncScheduler @Inject constructor(
    @ApplicationContext private val context: Context,
    private val syncDao: NetworkSyncDao,
) {

    fun schedule(pair: SyncPairEntity) {
        if (!pair.autoEnabled || pair.id <= 0) {
            cancel(pair.id)
            return
        }
        // 「音乐库新增歌曲时同步」不是定时任务：不排周期 Work，等曲库新增歌曲时由
        // [LibraryNewSongWatcher] 调 [syncOnNewLibrarySongs] 触发一次性同步。
        if (pair.intervalMinutes == SyncPairEntity.INTERVAL_ON_NEW_SONG) {
            cancel(pair.id)
            return
        }
        if (pair.mode == SyncPairEntity.MODE_TWOWAY) {
            cancel(pair.id)
            return
        }
        val interval = when (pair.intervalMinutes) {
            SyncPairEntity.INTERVAL_WEEKLY -> SyncPairEntity.INTERVAL_WEEKLY
            SyncPairEntity.INTERVAL_MONTHLY -> SyncPairEntity.INTERVAL_MONTHLY
            else -> SyncPairEntity.INTERVAL_DAILY
        }.toLong()
        val constraints = constraintsFor(pair)
        val request = PeriodicWorkRequestBuilder<NetworkSyncWorker>(interval, TimeUnit.MINUTES)
            .setConstraints(constraints)
            .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 10, TimeUnit.MINUTES)
            .setInputData(workDataOf(NetworkSyncWorker.KEY_PAIR_ID to pair.id))
            .build()
        WorkManager.getInstance(context).enqueueUniquePeriodicWork(
            workName(pair.id),
            ExistingPeriodicWorkPolicy.UPDATE,
            request,
        )
    }

    fun cancel(pairId: Long) {
        if (pairId <= 0) return
        WorkManager.getInstance(context).cancelUniqueWork(workName(pairId))
    }

    /**
     * 音乐库发现新歌：延迟 5 分钟再合并触发，避免批量导入一张专辑反复开跑。
     * 同一个方案用唯一的延迟任务名，连续新增会重置等待时间；不堆一串任务。
     */
    suspend fun syncOnNewLibrarySongs() {
        val pairs = runCatching { syncDao.pairs() }.getOrDefault(emptyList())
        pairs.filter {
            it.id > 0 && it.autoEnabled &&
                it.mode != SyncPairEntity.MODE_TWOWAY &&
                it.intervalMinutes == SyncPairEntity.INTERVAL_ON_NEW_SONG
        }.forEach { pair ->
            val request = OneTimeWorkRequestBuilder<NetworkSyncWorker>()
                .setInitialDelay(NEW_SONG_DEBOUNCE_MINUTES, TimeUnit.MINUTES)
                .setConstraints(constraintsFor(pair))
                .setInputData(workDataOf(NetworkSyncWorker.KEY_PAIR_ID to pair.id))
                .build()
            WorkManager.getInstance(context).enqueueUniqueWork(
                "network-sync-new-songs-${pair.id}",
                ExistingWorkPolicy.REPLACE,
                request,
            )
        }
    }

    /** 用户点「立即同步」时排一次前台可感知的一次性任务；目前由页面直接调 Runner。 */
    fun syncNow(pair: SyncPairEntity) {
        if (pair.id <= 0) return
        val request = OneTimeWorkRequestBuilder<NetworkSyncWorker>()
            .setConstraints(constraintsFor(pair))
            .setInputData(workDataOf(NetworkSyncWorker.KEY_PAIR_ID to pair.id))
            .build()
        WorkManager.getInstance(context).enqueueUniqueWork(
            "network-sync-once-${pair.id}",
            ExistingWorkPolicy.REPLACE,
            request,
        )
    }

    private fun constraintsFor(pair: SyncPairEntity): Constraints = Constraints.Builder()
        .setRequiredNetworkType(if (pair.wifiOnly) NetworkType.UNMETERED else NetworkType.CONNECTED)
        .setRequiresCharging(pair.chargingOnly)
        .build()

    private fun workName(pairId: Long) = "network-sync-$pairId"

    private companion object {
        const val NEW_SONG_DEBOUNCE_MINUTES = 5L
    }
}

class NetworkSyncWorker(
    appContext: Context,
    params: WorkerParameters,
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        val pairId = inputData.getLong(KEY_PAIR_ID, -1L)
        if (pairId <= 0L) return Result.failure()
        return try {
            val runner = EntryPointAccessors.fromApplication(
                applicationContext,
                NetworkSyncWorkerEntryPoint::class.java,
            ).runner()
            // 自动同步不弹冲突框；同一文件两边都改过时先跳过保留两份，绝不静默覆盖。
            runner.run(
                pairId,
                conflictResolver = { SyncConflictDecision(SyncConflictChoice.SKIP) },
            )
            Result.success()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Result.retry()
        }
    }

    companion object {
        const val KEY_PAIR_ID = "pair_id"
    }
}

@EntryPoint
@InstallIn(SingletonComponent::class)
interface NetworkSyncWorkerEntryPoint {
    fun runner(): NetworkSyncRunner
}
