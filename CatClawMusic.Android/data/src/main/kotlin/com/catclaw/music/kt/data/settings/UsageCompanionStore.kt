package com.catclaw.music.kt.data.settings

import android.content.Context
import com.catclaw.music.kt.data.db.LibraryDao
import dagger.hilt.android.qualifiers.ApplicationContext
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 「陪伴天数」的起点（第一次使用这个 App 的那天）。
 *
 * 之前统计页把起点写死成 2024-01-01，导致 2026 年装机的用户看到「陪伴天数 1067 天」，
 * 比项目存在时间还长。现在：
 * 1. 首次取用时写进 `catclaw_usage` 偏好文件，之后一直用这个日期（清历史/清播放记录也不变）；
 * 2. 老用户第一次升级到这个版本时没有记录：用**最早一条播放记录**（PlayHistory / PlaySession，
 *    存的是秒级时间戳）作为起点；一条都没有就按今天算（显示 1 天）。
 */
@Singleton
class UsageCompanionStore @Inject constructor(
    @ApplicationContext context: Context,
    private val dao: LibraryDao,
) {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    suspend fun firstDay(): LocalDate {
        prefs.getString(KEY_FIRST_DAY, null)?.let { raw ->
            runCatching { LocalDate.parse(raw) }.getOrNull()?.let { return it }
        }
        val day = earliestRecordedDay() ?: LocalDate.now()
        prefs.edit().putString(KEY_FIRST_DAY, day.toString()).apply()
        return day
    }

    private suspend fun earliestRecordedDay(): LocalDate? {
        val earliestSeconds = listOf(
            runCatching { dao.earliestHistorySeconds() }.getOrNull(),
            runCatching { dao.earliestSessionSeconds() }.getOrNull(),
        ).filterNotNull().minOrNull() ?: return null
        if (earliestSeconds <= 0L) return null
        return runCatching {
            Instant.ofEpochSecond(earliestSeconds).atZone(ZoneId.systemDefault()).toLocalDate()
        }.getOrNull()
    }

    private companion object {
        const val PREFS = "catclaw_usage"
        const val KEY_FIRST_DAY = "first_day"
    }
}
