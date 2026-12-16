package com.catclaw.music.kt.data.sync

import java.io.ByteArrayInputStream
import java.io.InputStream
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test

/** 方案的高级过滤项：仅音频 / 跳过隐藏，只影响参与同步的列表，不误删被过滤文件。 */
class FilteredSyncTreeTest {

    private class FakeTree : SyncTree {
        val listed = listOf(
            SyncFileInfo("Music/a.mp3", 10, 1),
            SyncFileInfo("Music/a.lrc", 2, 1),
            SyncFileInfo("Art/cover.jpg", 20, 1),
            SyncFileInfo("Music/song.flac", 30, 1),
            SyncFileInfo(".hidden/secret.flac", 40, 1),
            SyncFileInfo("@eaDir/preview.jpg", 5, 1),
        )
        val deleted = ArrayList<String>()
        override suspend fun list(): List<SyncFileInfo> = listed
        override suspend fun openRead(relativePath: String): InputStream = ByteArrayInputStream(ByteArray(0))
        override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo =
            SyncFileInfo(relativePath, size, 2)
        override suspend fun delete(relativePath: String) { deleted += relativePath }
    }

    @Test
    fun `audioOnly and skipHidden filter both sides without deleting excluded files`() = runBlocking {
        val fake = FakeTree()
        val filtered = FilteredSyncTree(fake, audioOnly = true, skipHidden = true)
        assertEquals(listOf("Music/a.mp3", "Music/song.flac"), filtered.list().map { it.relativePath })

        filtered.delete("Music/a.mp3")
        assertEquals(listOf("Music/a.mp3"), fake.deleted)
        val written = filtered.write("Music/b.mp3", ByteArrayInputStream(byteArrayOf(1, 2)), 2)
        assertEquals("Music/b.mp3", written?.relativePath)
    }

    @Test
    fun `all files still hide dot and thumbnail dirs when skipHidden is on`() = runBlocking {
        val fake = FakeTree()
        val filtered = FilteredSyncTree(fake, audioOnly = false, skipHidden = true)
        assertEquals(
            listOf("Music/a.mp3", "Music/a.lrc", "Art/cover.jpg", "Music/song.flac"),
            filtered.list().map { it.relativePath },
        )
        val all = FilteredSyncTree(fake, audioOnly = false, skipHidden = false)
        assertEquals(6, all.list().size)
    }
}
