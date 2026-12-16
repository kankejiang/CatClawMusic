package com.catclaw.music.kt.data.db.sync

import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.PrimaryKey
import com.catclaw.music.kt.data.sync.SyncLayout

/**
 * 一个「本地文件夹 ⇄ 网络文件夹」同步对。
 *
 * 刻意不复用主库 `ConnectionProfiles` / `Songs`：网络同步是独立能力，
 * 而且主库有与 MAUI 线上库逐表比对的 schema 闸门，不应为了同步功能改主库结构。
 */
@Entity(tableName = "SyncPairs")
data class SyncPairEntity(
    @PrimaryKey(autoGenerate = true) @ColumnInfo(name = "Id") val id: Long = 0,
    @ColumnInfo(name = "Name") val name: String,
    /** 对应主库 `ConnectionProfiles.Id`，当前只允许 WebDAV */
    @ColumnInfo(name = "ConnectionId") val connectionId: Int,
    /**
     * 旧版本的单个本机目录字段。
     *
     * 保留它是为了兼容已经建立过的同步对；新代码读写 [localRoots]，
     * 这个列只存第一个目录，避免升级时重建表。
     */
    @ColumnInfo(name = "LocalRootUri") val localRootUri: String,
    /** 本机目录列表，换行分隔；兼容路径和 SAF 树 URI。 */
    @ColumnInfo(name = "LocalRoots") val localRoots: String = "",
    /** 多个本机目录在 NAS 上的排布，见 [SyncLayout]。 */
    @ColumnInfo(name = "LayoutMode") val layoutMode: Int = SyncLayout.MERGE,
    /** WebDAV 目录路径，例如 `/Music` */
    @ColumnInfo(name = "RemoteRootPath") val remoteRootPath: String,
    /** 自动同步开关 */
    @ColumnInfo(name = "AutoEnabled") val autoEnabled: Boolean = true,
    /** 0 = 本机为权威源，1 = 远端为权威源；自动同步只执行一个方向 */
    @ColumnInfo(name = "Authority") val authority: Int = AUTHORITY_LOCAL,
    @ColumnInfo(name = "IntervalMinutes") val intervalMinutes: Int = 60,
    @ColumnInfo(name = "WifiOnly") val wifiOnly: Boolean = true,
    /**
     * 同步来源：[SOURCE_FOLDERS] = 手选的「本机文件夹」；[SOURCE_LIBRARY] = 应用「音乐库」
     * （`Songs` 里 `Source = 0` 的全部本地歌曲）。两者二选一。
     */
    @ColumnInfo(name = "SourceMode") val sourceMode: Int = SOURCE_FOLDERS,
    /**
     * 权威源为本机时：上传成功后删除手机上的源文件，只在 NAS 保留副本（释放手机存储空间）。
     * 只对「本机 → NAS」方向生效；开启后不会因为本机文件被释放而删除 NAS 上的文件。
     */
    @ColumnInfo(name = "FreeLocalSpace") val freeLocalSpace: Boolean = false,
    /** 方案目的：0=备份到 NAS，1=从 NAS 下载，2=双向同步（高级，后端暂未支持）。 */
    @ColumnInfo(name = "Mode") val mode: Int = MODE_BACKUP,
    /** 自动同步是否要求充电（WorkManager 约束）。 */
    @ColumnInfo(name = "ChargingOnly") val chargingOnly: Boolean = false,
    /** 仅同步音频文件，跳过封面/歌词/其他侧车。 */
    @ColumnInfo(name = "AudioOnly") val audioOnly: Boolean = true,
    /** 跳过 `.hidden` 与系统缩略图目录。 */
    @ColumnInfo(name = "SkipHidden") val skipHidden: Boolean = true,
    /** 首次同步只合并、不删除，成功后置 true */
    @ColumnInfo(name = "FirstSyncDone") val firstSyncDone: Boolean = false,
    @ColumnInfo(name = "LastSyncAt") val lastSyncAt: Long = 0,
    @ColumnInfo(name = "LastResult") val lastResult: String? = null,
) {
    companion object {
        const val AUTHORITY_LOCAL = 0
        const val AUTHORITY_REMOTE = 1

        const val SOURCE_FOLDERS = 0
        const val SOURCE_LIBRARY = 1

        /** 「同步间隔」的特殊值：不按时间，而是在「音乐库新增歌曲时」触发。 */
        const val INTERVAL_ON_NEW_SONG = -1
        const val INTERVAL_DAILY = 1440
        const val INTERVAL_WEEKLY = 10080
        const val INTERVAL_MONTHLY = 43200

        const val MODE_BACKUP = 0
        const val MODE_DOWNLOAD = 1
        const val MODE_TWOWAY = 2
    }
}

/**
 * 「释放手机空间」后保留的云端索引条目。
 *
 * 上传校验通过、原音频已从手机删除、曲库行已转为 WebDAV 源后写一条；
 * 方案详情用它列出「仅 NAS」的歌曲，而不是让用户面对空文件夹或空音频占位。
 */
@Entity(tableName = "SyncReleasedFiles", primaryKeys = ["PairId", "RelativePath"])
data class SyncReleasedFileEntity(
    @ColumnInfo(name = "PairId") val pairId: Long,
    @ColumnInfo(name = "RelativePath") val relativePath: String,
    @ColumnInfo(name = "SongId") val songId: Int,
    @ColumnInfo(name = "Title") val title: String,
    @ColumnInfo(name = "Size") val size: Long,
    @ColumnInfo(name = "RemotePath") val remotePath: String,
    @ColumnInfo(name = "ReleasedAt") val releasedAt: Long,
)

/**
 * 上次成功同步后的文件指纹。
 *
 * 自动同步靠它判断「另一边删除的文件，是正常删除还是还没同步的新增」；
 * 子目录模式的相对路径带 `<子目录>/` 前缀，不同挂载点的同名文件不会互相覆盖基线。
 */
@Entity(tableName = "SyncFiles", primaryKeys = ["PairId", "RelativePath"])
data class SyncFileEntity(
    @ColumnInfo(name = "PairId") val pairId: Long,
    @ColumnInfo(name = "RelativePath") val relativePath: String,
    @ColumnInfo(name = "LocalSize") val localSize: Long = 0,
    @ColumnInfo(name = "LocalModified") val localModified: Long = 0,
    @ColumnInfo(name = "RemoteSize") val remoteSize: Long = 0,
    @ColumnInfo(name = "RemoteEtag") val remoteEtag: String? = null,
    @ColumnInfo(name = "RemoteModified") val remoteModified: Long = 0,
    @ColumnInfo(name = "LastSyncedAt") val lastSyncedAt: Long = 0,
)
