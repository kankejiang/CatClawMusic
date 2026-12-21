package com.catclaw.music.kt.data.remote

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RemoteCoverPathRepairTest {

    @Test
    fun `旧 WebDAV 导入把别的歌的侧车封面套过来时应当清理`() {
        assertTrue(
            isLegacyMisassignedSidecarCover(
                "/Music/田馥甄 - 爱着爱着就永远.flac",
                "/Music/HITA - 赤伶.jpg",
            ),
        )
        // 路径编码/反斜杠差异也能识别
        assertTrue(
            isLegacyMisassignedSidecarCover(
                "/Music/杨丞琳 - 年轮说.flac",
                "\\Music\\HITA - 赤伶.PNG",
            ),
        )
    }

    @Test
    fun `正确的逐曲同名封面与通用目录封面不能清`() {
        assertFalse(
            isLegacyMisassignedSidecarCover(
                "/Music/田馥甄 - 爱着爱着就永远.flac",
                "/Music/田馥甄 - 爱着爱着就永远.jpg",
            ),
        )
        assertFalse(
            isLegacyMisassignedSidecarCover(
                "/Music/田馥甄 - 爱着爱着就永远.flac",
                "/Music/cover.jpg",
            ),
        )
        assertFalse(
            isLegacyMisassignedSidecarCover(
                "/Music/田馥甄 - 爱着爱着就永远.flac",
                "/Music/folder.png",
            ),
        )
        // 同名不同扩展名大小写不敏感
        assertFalse(
            isLegacyMisassignedSidecarCover(
                "/Music/Song.FLAC",
                "/Music/song.JPG",
            ),
        )
    }

    @Test
    fun `不同目录或非图片不认为是旧目录兜底`() {
        assertFalse(
            isLegacyMisassignedSidecarCover(
                "/Music/A/song.flac",
                "/Music/B/other.jpg",
            ),
        )
        assertFalse(isLegacyMisassignedSidecarCover("/Music/song.flac", "/Music/other.txt"))
        assertFalse(isLegacyMisassignedSidecarCover(null, "/Music/other.jpg"))
        assertFalse(isLegacyMisassignedSidecarCover("/Music/song.flac", null))
    }

    @Test
    fun `同一首歌的封面无论编码还是解码都不算错配`() {
        val audio = "/Music/%E5%A6%82%E6%84%BF%20-%20%E7%8E%8B%E8%8F%B2.flac"
        assertFalse(
            "remoteId 原样保存编码路径，cover 可能是解码后的中文，解码后再比不应误清",
            isLegacyMisassignedSidecarCover(audio, "/Music/如愿 - 王菲.jpg"),
        )
        assertFalse(
            isLegacyMisassignedSidecarCover(audio, "/Music/%E5%A6%82%E6%84%BF%20-%20%E7%8E%8B%E8%8F%B2.jpg"),
        )
        assertTrue(
            isLegacyMisassignedSidecarCover(audio, "/Music/杨丞琳 - 年轮说.jpg"),
        )
    }

    @Test
    fun `已落盘的应用内封面不能被旧封面清理误删`() {
        val badRemote = "/Music/HITA - 赤伶.jpg"
        val localCover = "/data/user/0/com.catclaw.music.kt/files/remote_covers/5578.jpg"
        assertFalse(
            "本地 filesDir 图片是补全/封面匹配的成果，不是远端错配侧车",
            coverArtPointsToRemoteCover(localCover, badRemote),
        )
        assertTrue(
            "仍是那张错误远端侧车的 URL 才需要一起清",
            coverArtPointsToRemoteCover(
                "http://server:pass@10.0.0.101:5005/Music/HITA%20-%20%E8%B5%A4%E4%BC%B6.jpg",
                badRemote,
            ),
        )
        assertTrue("空封面列无需保留", coverArtPointsToRemoteCover(null, badRemote))
        assertFalse(
            "指向其它有效图片的远端 URL 也不能当成旧错配一并清",
            coverArtPointsToRemoteCover(
                "http://server:pass@10.0.0.101:5005/Music/other.jpg",
                badRemote,
            ),
        )
    }

    @Test
    fun `SMB 的 smb 地址解码后也能清理错配的逐曲封面`() {
        val remoteId = "smb://user:pass@10.0.0.101:445/Music/Music/%E6%9D%A8%E4%B8%9E%E7%90%B3%20-%20%E5%B9%B4%E8%BD%AE%E8%AF%B4.flac"
        assertTrue(isLegacyMisassignedSidecarCover(remoteId, "\\Music\\HITA - 赤伶.jpg"))
        assertFalse(isLegacyMisassignedSidecarCover(remoteId, "\\Music\\cover.jpg"))
        assertFalse(
            isLegacyMisassignedSidecarCover(
                remoteId,
                "\\Music\\杨丞琳 - 年轮说.jpg",
            ),
        )
    }
}
