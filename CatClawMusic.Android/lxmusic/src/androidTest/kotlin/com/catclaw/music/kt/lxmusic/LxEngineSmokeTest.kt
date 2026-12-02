package com.catclaw.music.kt.lxmusic

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.catclaw.music.kt.lxmusic.runtime.LxEngine
import com.catclaw.music.kt.lxmusic.runtime.LxHost
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/**
 * P0/P2 验收：QuickJS 能加载 lx-core.js，`init` 返回 5 个源，`kw` 搜索能出结果，
 * 并且 kw 榜单歌曲能取到（回归 `lx-bundle` 里的 kbangserver 兜底补丁）。
 *
 * 需要真机/模拟器与网络：`.\gradlew.bat :lxmusic:connectedAndroidTest`
 */
@RunWith(AndroidJUnit4::class)
class LxEngineSmokeTest {

    private fun newEngine(context: Context) = LxEngine(LxHost()) {
        context.assets.open("lx/lx-core.js").bufferedReader().use { it.readText() }
    }

    @Test
    fun initAndKwSearch() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val engine = newEngine(context)
        try {
            val loadMs = engine.load()
            println("[lx-smoke] loadMs=$loadMs")

            val init = engine.call("init")
            assertTrue("init failed: ${init.error}", init.ok)
            val sources = init.valueJson ?: ""
            println("[lx-smoke] sources=$sources")
            LxSourceRegistry.ids().forEach { id ->
                assertTrue("missing source $id", sources.contains("\"$id\""))
            }

            val startedAt = System.currentTimeMillis()
            val search = engine.call("search", """{"source":"kw","name":"周杰伦"}""")
            val searchMs = System.currentTimeMillis() - startedAt
            assertTrue("search failed: ${search.error}", search.ok)
            val value = search.valueJson ?: ""
            println("[lx-smoke] searchMs=$searchMs, resultLength=${value.length}")
            assertTrue("search returned empty result", value.length > 20)
        } finally {
            engine.close()
        }
    }

    /** kw 榜单列表 + 歌曲列表（后者回归 lx-core.js 里 kw 榜单接口的兜底补丁）。 */
    @Test
    fun kwLeaderboardSongs() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val engine = newEngine(context)
        try {
            engine.load()
            val init = engine.call("init")
            assertTrue("init failed: ${init.error}", init.ok)

            val boards = engine.call("leaderboardList", """{"source":"kw"}""")
            assertTrue("leaderboardList failed: ${boards.error}", boards.ok)
            val boardsJson = boards.valueJson ?: ""
            println("[lx-smoke] boardsLength=${boardsJson.length}")
            assertTrue("leaderboard list empty", boardsJson.length > 100)

            val boardId = Regex("\"id\"\\s*:\\s*\"([^\"]+)\"").find(boardsJson)?.groupValues?.get(1)
            assertTrue("board id not found", boardId != null)

            val startedAt = System.currentTimeMillis()
            val songs = engine.call("leaderboardSongs", """{"source":"kw","id":"$boardId","page":1}""")
            val songsMs = System.currentTimeMillis() - startedAt
            assertTrue("leaderboardSongs failed: ${songs.error}", songs.ok)
            val songsJson = songs.valueJson ?: ""
            println("[lx-smoke] board=$boardId songsMs=$songsMs songsLength=${songsJson.length}")
            assertTrue("leaderboard songs empty", songsJson.length > 500)
            assertTrue("leaderboard songs missing songmid", songsJson.contains("\"songmid\""))
        } finally {
            engine.close()
        }
    }

    /** 本轮新增的源能力：歌单排序 / 搜索歌单 / 歌曲详情页链接 / 封面。 */
    @Test
    fun newSourceHandlers() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val engine = newEngine(context)
        try {
            engine.load()
            val init = engine.call("init")
            assertTrue("init failed: ${init.error}", init.ok)

            val sorts = engine.call("songListSorts", """{"source":"kw"}""")
            assertTrue("songListSorts failed: ${sorts.error}", sorts.ok)
            val sortsJson = sorts.valueJson ?: ""
            println("[lx-smoke] sorts=$sortsJson")
            assertTrue("songList sorts empty", sortsJson.length > 10)

            val playlists = engine.call(
                "songListSearch",
                """{"source":"kw","name":"周杰伦","page":1,"limit":20}""",
            )
            assertTrue("songListSearch failed: ${playlists.error}", playlists.ok)
            val playlistsJson = playlists.valueJson ?: ""
            println("[lx-smoke] playlistsLength=${playlistsJson.length}")
            assertTrue("songListSearch empty", playlistsJson.length > 200)
            assertTrue("songListSearch missing source", playlistsJson.contains("\"source\""))

            val search = engine.call("search", """{"source":"kw","name":"周杰伦"}""")
            assertTrue("search failed: ${search.error}", search.ok)
            val songId = Regex("\"songmid\"\\s*:\\s*\"([^\"]+)\"")
                .find(search.valueJson ?: "")
                ?.groupValues?.get(1)
            assertTrue("no songmid to test detail url/pic", songId != null)
            // kw 的详情页与封面都只需要 songmid，最小 musicInfo 就够，避免从搜索 JSON 里抠嵌套对象
            val musicInfo = """{"songmid":"$songId"}"""

            val detail = engine.call("musicDetailUrl", """{"source":"kw","musicInfo":$musicInfo}""")
            assertTrue("musicDetailUrl failed: ${detail.error}", detail.ok)
            val detailJson = detail.valueJson ?: ""
            println("[lx-smoke] detail=$detailJson")
            assertTrue("detail url should be a kw link", detailJson.contains("kuwo.cn"))

            val pic = engine.call("pic", """{"source":"kw","musicInfo":$musicInfo}""")
            assertTrue("pic failed: ${pic.error}", pic.ok)
            println("[lx-smoke] pic=${pic.valueJson}")
        } finally {
            engine.close()
        }
    }
}
