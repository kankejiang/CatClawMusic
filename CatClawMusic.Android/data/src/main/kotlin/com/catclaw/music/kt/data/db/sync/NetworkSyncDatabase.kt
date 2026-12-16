package com.catclaw.music.kt.data.db.sync

import android.content.Context
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase

/**
 * 网络同步专用库。
 *
 * 独立的理由见 [SyncPairEntity]：主库 `catclaw.db` 的 schema 必须与 MAUI
 * 线上库逐表一致，同步状态是新功能，不能混进去。
 */
@Database(
    entities = [SyncPairEntity::class, SyncFileEntity::class, SyncReleasedFileEntity::class],
    version = 4,
    exportSchema = false,
)
abstract class NetworkSyncDatabase : RoomDatabase() {

    abstract fun syncDao(): NetworkSyncDao

    companion object {
        const val NAME = "network_sync.db"

        fun create(context: Context): NetworkSyncDatabase =
            Room.databaseBuilder(context.applicationContext, NetworkSyncDatabase::class.java, NAME)
                .addMigrations(MIGRATION_1_2, MIGRATION_2_3, MIGRATION_3_4)
                .fallbackToDestructiveMigration(dropAllTables = true)
                .build()

        /**
         * v1 只有单个 `LocalRootUri`。升级时保留同步对，把旧目录写进新的
         * `LocalRoots`，并默认按「合并到同一目录」解释，行为和旧版一致。
         */
        private val MIGRATION_1_2 = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN LocalRoots TEXT NOT NULL DEFAULT ''")
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN LayoutMode INTEGER NOT NULL DEFAULT 0")
                db.execSQL(
                    "UPDATE SyncPairs SET LocalRoots = LocalRootUri " +
                        "WHERE LocalRoots = '' AND LocalRootUri <> ''",
                )
            }
        }

        /**
         * v3：同步来源二选一（[SyncPairEntity.SOURCE_FOLDERS] 本机文件夹 / [SyncPairEntity.SOURCE_LIBRARY] 音乐库）
         * 与「释放手机存储空间」开关。默认值让旧同步对的行为完全不变（还是手选文件夹、不删本机文件）。
         */
        private val MIGRATION_2_3 = object : Migration(2, 3) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN SourceMode INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN FreeLocalSpace INTEGER NOT NULL DEFAULT 0")
            }
        }

        /**
         * v4：引导式「同步方案」所需的方案目的/条件/过滤项，以及释放空间后的云端索引条目。
         * 旧数据：远端权威源记为下载方案；旧的小时间隔统一升级为每天（原型只按天/周/月排）。
         */
        private val MIGRATION_3_4 = object : Migration(3, 4) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN Mode INTEGER NOT NULL DEFAULT 0")
                db.execSQL("UPDATE SyncPairs SET Mode = 1 WHERE Authority = 1")
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN ChargingOnly INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN AudioOnly INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE SyncPairs ADD COLUMN SkipHidden INTEGER NOT NULL DEFAULT 1")
                db.execSQL(
                    "UPDATE SyncPairs SET IntervalMinutes = 1440 " +
                        "WHERE IntervalMinutes NOT IN (-1, 1440, 10080, 43200)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `SyncReleasedFiles` (" +
                        "`PairId` INTEGER NOT NULL, `RelativePath` TEXT NOT NULL, " +
                        "`SongId` INTEGER NOT NULL, `Title` TEXT NOT NULL, " +
                        "`Size` INTEGER NOT NULL, `RemotePath` TEXT NOT NULL, " +
                        "`ReleasedAt` INTEGER NOT NULL, PRIMARY KEY(`PairId`, `RelativePath`))",
                )
            }
        }
    }
}
