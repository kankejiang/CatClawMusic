package com.catclaw.music.kt.service

import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.netease.NeteaseApiClient
import com.catclaw.music.kt.data.netease.NeteasePlayUrlResolver
import com.catclaw.music.kt.data.netease.NeteaseSongMapper
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.data.repository.netease.NeteaseLikeRepository
import com.catclaw.music.kt.data.repository.netease.NeteaseAccountRepository
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import com.catclaw.music.kt.ui.songid.RecognizedSong
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 识曲结果 → 现有播放器。
 *
 * 不另造播放器：识别出的网易云 songId 先取直链，再映射成 core Song 塞进当前队列。
 * 没版权/没直链时返回失败，由识曲面板转搜索版本。
 */
@Singleton
class RecognitionPlayback @Inject constructor(
    private val api: NeteaseApiClient,
    private val resolver: NeteasePlayUrlResolver,
    private val controller: PlayerController,
    private val playbackSession: PlaybackSessionStarter,
    private val likes: NeteaseLikeRepository,
    private val account: NeteaseAccountRepository,
) {
    data class Outcome(
        val started: Boolean,
        val trial: Boolean = false,
        val title: String = "",
        val message: String? = null,
    )

    suspend fun play(song: RecognizedSong): Outcome {
        val resolved = runCatching { resolver.resolve(song.id) }.getOrNull()
        val url = resolved?.url ?: runCatching { api.fallbackPlayUrl(song.id.toString()) }.getOrNull()
        if (url.isNullOrBlank()) {
            return Outcome(false, message = "这首歌暂时没有可播放地址")
        }
        val online = OnlineSong(
            id = song.id.toString(),
            title = song.title,
            artist = song.artists,
            album = song.album,
            coverUrl = song.coverUrl,
        )
        return playOnline(online, url, resolved?.trial == true)
    }

    suspend fun playOnline(online: OnlineSong): Outcome {
        val resolved = runCatching { resolver.resolve(online.id.toLongOrNull() ?: return Outcome(false, message = "歌曲 ID 无效")) }.getOrNull()
        val url = resolved?.url ?: runCatching { api.fallbackPlayUrl(online.id) }.getOrNull()
        if (url.isNullOrBlank()) return Outcome(false, message = "这首歌暂时没有可播放地址")
        return playOnline(online, url, resolved?.trial == true)
    }

    private suspend fun playOnline(online: OnlineSong, url: String, trial: Boolean): Outcome {
        return runCatching {
            val song = NeteaseSongMapper.toQueueSong(online, 0, url)
            playbackSession.ensure()
            controller.playSongs(listOf(song), 0)
            Outcome(true, trial = trial, title = online.title)
        }.getOrElse {
            Outcome(false, message = it.message ?: "播放失败")
        }
    }

    fun isLiked(songId: Long): Boolean = likes.likedIds.value.contains(songId.toString())

    suspend fun toggleFavorite(song: RecognizedSong): Result<Boolean> {
        if (!account.loggedIn.value) {
            return Result.failure(IllegalStateException("请先登录网易云账号"))
        }
        val id = song.id.toString()
        val current = likes.likedIds.value
        val target = id !in current
        val ok = runCatching { api.likeSong(id, target) }.getOrDefault(false)
        if (!ok) return Result.failure(IllegalStateException("收藏失败，请稍后再试"))
        likes.adopt(if (target) current + id else current - id)
        return Result.success(target)
    }

    suspend fun search(song: RecognizedSong, limit: Int = 5): List<OnlineSong> {
        if (song.title.isBlank()) return emptyList()
        return runCatching {
            api.searchSongs("${song.title} ${song.artists}".trim(), page = 1, pageSize = limit)
                ?.take(limit)
                .orEmpty()
        }.getOrDefault(emptyList())
    }
}
