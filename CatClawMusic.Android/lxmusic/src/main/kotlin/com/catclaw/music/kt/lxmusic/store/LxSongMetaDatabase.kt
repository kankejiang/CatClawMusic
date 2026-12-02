package com.catclaw.music.kt.lxmusic.store

import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.RoomDatabase
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase

/**
 * lx 的 MusicInfo 字段很多（songmid/hash/copyrightId/qualitys/interval…），
 * 不能只存 remoteId。这里按 remoteId 存原始 JSON，起播/歌词时再还原。
 */
@Entity(tableName = "lx_song_meta")
data class LxSongMetaEntity(
    @PrimaryKey val remoteId: String,
    val rawJson: String,
    val updatedAt: Long,
)

@Dao
interface LxSongMetaDao {
    @Query("SELECT rawJson FROM lx_song_meta WHERE remoteId = :remoteId LIMIT 1")
    suspend fun get(remoteId: String): String?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun put(entity: LxSongMetaEntity)

    @Query("DELETE FROM lx_song_meta WHERE updatedAt < :before")
    suspend fun deleteOlderThan(before: Long)
}

/**
 * LX 歌单 -> 本地歌单的映射。
 *
 * 为什么不加到 catclaw.db 的 Playlists 上：那张表要跟 MAUI 线上库逐列对齐
 * （`SchemaParityTest`），不能为 LX 加列。所以来源/外部 id/封面放在独立的 lx.db，
 * 歌单页按 `localPlaylistId` 关联即可显示角标。
 */
@Entity(tableName = "lx_playlist_link")
data class LxPlaylistLinkEntity(
    @PrimaryKey val localPlaylistId: Int,
    val source: String,
    val externalId: String,
    val title: String,
    val coverUrl: String?,
    val importedAt: Long,
)

@Dao
interface LxPlaylistLinkDao {
    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun put(entity: LxPlaylistLinkEntity)

    @Query("SELECT * FROM lx_playlist_link")
    suspend fun all(): List<LxPlaylistLinkEntity>

    @Query("SELECT * FROM lx_playlist_link WHERE localPlaylistId = :localPlaylistId LIMIT 1")
    suspend fun byLocalId(localPlaylistId: Int): LxPlaylistLinkEntity?

    @Query("DELETE FROM lx_playlist_link WHERE localPlaylistId = :localPlaylistId")
    suspend fun delete(localPlaylistId: Int)
}

@Database(
    entities = [LxSongMetaEntity::class, LxPlaylistLinkEntity::class],
    version = 2,
    exportSchema = true,
)
abstract class LxSongMetaDatabase : RoomDatabase() {
    abstract fun metaDao(): LxSongMetaDao
    abstract fun playlistLinkDao(): LxPlaylistLinkDao

    companion object {
        val MIGRATION_1_2 = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `lx_playlist_link` (" +
                        "`localPlaylistId` INTEGER NOT NULL, " +
                        "`source` TEXT NOT NULL, " +
                        "`externalId` TEXT NOT NULL, " +
                        "`title` TEXT NOT NULL, " +
                        "`coverUrl` TEXT, " +
                        "`importedAt` INTEGER NOT NULL, " +
                        "PRIMARY KEY(`localPlaylistId`))",
                )
            }
        }
    }
}
