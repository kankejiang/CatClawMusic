package com.catclaw.music.kt.data.db.sync

import androidx.room.Dao
import androidx.room.Query
import androidx.room.Upsert
import kotlinx.coroutines.flow.Flow

@Dao
interface NetworkSyncDao {

    @Query("SELECT * FROM SyncPairs ORDER BY Id ASC")
    fun observePairs(): Flow<List<SyncPairEntity>>

    @Query("SELECT * FROM SyncPairs ORDER BY Id ASC")
    suspend fun pairs(): List<SyncPairEntity>

    @Query("SELECT * FROM SyncPairs WHERE Id = :id")
    suspend fun pair(id: Long): SyncPairEntity?

    @Upsert
    suspend fun upsertPair(pair: SyncPairEntity): Long

    @Query("DELETE FROM SyncPairs WHERE Id = :id")
    suspend fun deletePair(id: Long)

    @Query("DELETE FROM SyncFiles WHERE PairId = :pairId")
    suspend fun clearFiles(pairId: Long)

    @Query("SELECT * FROM SyncFiles WHERE PairId = :pairId")
    suspend fun files(pairId: Long): List<SyncFileEntity>

    @Upsert
    suspend fun upsertFiles(files: List<SyncFileEntity>)
}
