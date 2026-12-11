package com.catclaw.music.kt.data.db.sync

import android.content.Context
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase

/**
 * 网络同步专用库。
 *
 * 独立的理由见 [SyncPairEntity]：主库 `catclaw.db` 的 schema 必须与 MAUI
 * 线上库逐表一致，同步状态是新功能，不能混进去。
 */
@Database(
    entities = [SyncPairEntity::class, SyncFileEntity::class],
    version = 1,
    exportSchema = false,
)
abstract class NetworkSyncDatabase : RoomDatabase() {

    abstract fun syncDao(): NetworkSyncDao

    companion object {
        const val NAME = "network_sync.db"

        fun create(context: Context): NetworkSyncDatabase =
            Room.databaseBuilder(context.applicationContext, NetworkSyncDatabase::class.java, NAME)
                .fallbackToDestructiveMigration(dropAllTables = true)
                .build()
    }
}
