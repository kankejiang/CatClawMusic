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
 * WorkManager 的最小周期是 15 分钟；这里只接受界面上的 30 分钟起。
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
        val interval = pair.intervalMinutes.coerceAtLeast(15).toLong()
        val constraints = Constraints.Builder()
            .setRequiredNetworkType(
                if (pair.wifiOnly) NetworkType.UNMETERED else NetworkType.CONNECTED,
            )
            .build()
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
     * 音乐库发现新歌：把所有开启「自动同步」且间隔选了「音乐库新增歌曲时」的同步对各排一次立即同步。
     * 用和「立即同步」同一个一次性 Work 名，重复触发会覆盖，不会堆一串任务。
     */
    suspend fun syncOnNewLibrarySongs() {
        val pairs = runCatching { syncDao.pairs() }.getOrDefault(emptyList())
        pairs.filter {
            it.id > 0 && it.autoEnabled && it.intervalMinutes == SyncPairEntity.INTERVAL_ON_NEW_SONG
        }.forEach { syncNow(it) }
    }

    /** 用户点「立即同步」时排一次前台可感知的一次性任务；目前由页面直接调 Runner。 */
    fun syncNow(pair: SyncPairEntity) {
        if (pair.id <= 0) return
        val request = OneTimeWorkRequestBuilder<NetworkSyncWorker>()
            .setInputData(workDataOf(NetworkSyncWorker.KEY_PAIR_ID to pair.id))
            .build()
        WorkManager.getInstance(context).enqueueUniqueWork(
            "network-sync-once-${pair.id}",
            ExistingWorkPolicy.REPLACE,
            request,
        )
    }

    private fun workName(pairId: Long) = "network-sync-$pairId"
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
            runner.run(pairId)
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
