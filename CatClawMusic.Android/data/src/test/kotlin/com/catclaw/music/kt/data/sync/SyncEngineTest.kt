package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.data.db.sync.SyncFileEntity
import java.io.ByteArrayInputStream
import java.io.InputStream
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class SyncEngineTest {

    @Test
    fun firstSyncIsUnionAndNeverDeletes() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a", "same.mp3" to "same"))
        val remote = FakeTree(mapOf("b.mp3" to "b", "same.mp3" to "same"))

        val result = SyncEngine.sync(
            pairId = 1,
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
            local = local,
            remote = remote,
            known = emptyMap(),
        )

        assertEquals(1, result.report.uploaded)
        assertEquals(1, result.report.downloaded)
        assertEquals(0, result.report.deletedLocal)
        assertEquals(0, result.report.deletedRemote)
        assertTrue(local.files.containsKey("b.mp3"))
        assertTrue(remote.files.containsKey("a.mp3"))
    }

    @Test
    fun mirrorDeleteOnLaterRun() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a"))
        val remote = FakeTree(mapOf("a.mp3" to "a", "old.mp3" to "old"))
        val known = mapOf(
            "a.mp3" to state("a.mp3", local, remote),
        )

        val result = SyncEngine.sync(
            pairId = 1,
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            local = local,
            remote = remote,
            known = known,
        )

        assertEquals(1, result.report.deletedRemote)
        assertTrue(!remote.files.containsKey("old.mp3"))
        assertTrue(remote.files.containsKey("a.mp3"))
    }

    @Test
    fun keepPolicyLeavesExtraFile() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a"))
        val remote = FakeTree(mapOf("a.mp3" to "a", "old.mp3" to "old"))

        val result = SyncEngine.sync(
            pairId = 1,
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
            local = local,
            remote = remote,
            known = mapOf("a.mp3" to state("a.mp3", local, remote)),
        )

        assertEquals(0, result.report.deletedRemote)
        assertTrue(remote.files.containsKey("old.mp3"))
    }

    @Test
    fun remoteAuthorityDownloadsNewFile() = runTest {
        val local = FakeTree(emptyMap())
        val remote = FakeTree(mapOf("new.mp3" to "payload"))

        val result = SyncEngine.sync(
            pairId = 1,
            direction = SyncDirection.REMOTE_TO_LOCAL,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            local = local,
            remote = remote,
            known = emptyMap(),
        )

        assertEquals(1, result.report.downloaded)
        assertEquals("payload", local.files["new.mp3"])
    }

    @Test
    fun unchangedFileIsSkippedAfterBaseline() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a"))
        val remote = FakeTree(mapOf("a.mp3" to "a"))
        val baseline = state("a.mp3", local, remote)

        val result = SyncEngine.sync(
            pairId = 1,
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            local = local,
            remote = remote,
            known = mapOf("a.mp3" to baseline),
        )

        assertEquals(0, result.report.uploaded)
        assertEquals(1, result.report.skipped)
    }

    private fun state(path: String, local: FakeTree, remote: FakeTree): SyncFileEntity {
        val l = local.files[path] ?: ""
        val r = remote.files[path] ?: ""
        return SyncFileEntity(
            pairId = 1,
            relativePath = path,
            localSize = l.length.toLong(),
            localModified = 0,
            remoteSize = r.length.toLong(),
            remoteEtag = null,
            remoteModified = 0,
            lastSyncedAt = 0,
        )
    }

    private class FakeTree(
        initial: Map<String, String>,
    ) : SyncTree {
        val files: MutableMap<String, String> = initial.toMutableMap()
        override suspend fun list(): List<SyncFileInfo> = files.keys.map { path ->
            SyncFileInfo(path, files.getValue(path).length.toLong(), 0)
        }

        override suspend fun openRead(relativePath: String): InputStream =
            ByteArrayInputStream(files.getValue(relativePath).toByteArray())

        override suspend fun write(relativePath: String, input: InputStream, size: Long) {
            files[relativePath] = input.readBytes().decodeToString()
        }

        override suspend fun delete(relativePath: String) {
            files.remove(relativePath)
        }
    }
}
