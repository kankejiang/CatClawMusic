package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.data.db.sync.SyncFileEntity
import java.io.ByteArrayInputStream
import java.io.InputStream
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SyncEngineTest {

    @Test
    fun firstSyncIsUnionAndNeverDeletes() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a", "same.mp3" to "same"))
        val remote = FakeTree(mapOf("b.mp3" to "b", "same.mp3" to "same"))

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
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
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            known = known,
        )

        assertEquals(1, result.report.deletedRemote)
        assertFalse(remote.files.containsKey("old.mp3"))
        assertTrue(remote.files.containsKey("a.mp3"))
    }

    @Test
    fun keepPolicyLeavesExtraFile() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a"))
        val remote = FakeTree(mapOf("a.mp3" to "a", "old.mp3" to "old"))

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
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
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.REMOTE_TO_LOCAL,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            known = emptyMap(),
        )

        assertEquals(1, result.report.downloaded)
        assertEquals("payload", local.files["new.mp3"])
        assertEquals("new.mp3", result.report.downloadedFiles.single().relativePath)
    }

    @Test
    fun unchangedFileIsSkippedAfterBaseline() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a"))
        val remote = FakeTree(mapOf("a.mp3" to "a"))
        val baseline = state("a.mp3", local, remote)

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            known = mapOf("a.mp3" to baseline),
        )

        assertEquals(0, result.report.uploaded)
        assertEquals(1, result.report.skipped)
    }

    @Test
    fun firstSyncSameNameDifferentSizeAsksBeforeOverwrite() = runTest {
        val local = FakeTree(mapOf("song.mp3" to "local-version"))
        val remote = FakeTree(mapOf("song.mp3" to "nas-version"))
        var asked = 0

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
            known = emptyMap(),
            conflictResolver = {
                asked++
                assertEquals(SyncConflictReason.FIRST_SYNC_DIFFERENT, it.reason)
                SyncConflictDecision(SyncConflictChoice.KEEP_TARGET)
            },
        )

        assertEquals(1, asked)
        assertEquals(1, result.report.kept)
        assertEquals("nas-version", remote.files["song.mp3"])
        assertEquals(0, result.report.uploaded)
        // 保留目标后要记基线，否则下次还会反复询问。
        assertEquals(1, result.files.size)
    }

    @Test
    fun conflictOverwriteReplacesTarget() = runTest {
        val local = FakeTree(mapOf("song.mp3" to "local-version"))
        val remote = FakeTree(mapOf("song.mp3" to "nas-version"))

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
            known = emptyMap(),
            conflictResolver = { SyncConflictDecision(SyncConflictChoice.OVERWRITE) },
        )

        assertEquals(1, result.report.uploaded)
        assertEquals("local-version", remote.files["song.mp3"])
    }

    @Test
    fun conflictSkipLeavesBaselineUnchanged() = runTest {
        val local = FakeTree(mapOf("song.mp3" to "local-version"))
        val remote = FakeTree(mapOf("song.mp3" to "nas-version"))

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
            known = emptyMap(),
            conflictResolver = { SyncConflictDecision(SyncConflictChoice.SKIP) },
        )

        assertEquals(1, result.report.skipped)
        assertTrue(result.files.isEmpty())
        assertEquals("nas-version", remote.files["song.mp3"])
    }

    @Test
    fun bothSidesChangedPromptsWithBothChangedReason() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "base"))
        val remote = FakeTree(mapOf("a.mp3" to "base"))
        val baseline = state("a.mp3", local, remote)
        local.files["a.mp3"] = "local-version"
        remote.files["a.mp3"] = "nas-version"
        var reason: SyncConflictReason? = null

        SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
            known = mapOf("a.mp3" to baseline),
            conflictResolver = {
                reason = it.reason
                SyncConflictDecision(SyncConflictChoice.OVERWRITE)
            },
        )

        assertEquals(SyncConflictReason.BOTH_CHANGED, reason)
    }

    @Test
    fun changedTargetOnlyPromptsWithTargetChangedReason() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "base"))
        val remote = FakeTree(mapOf("a.mp3" to "base"))
        val baseline = state("a.mp3", local, remote)
        remote.files["a.mp3"] = "nas-edited-version"
        var reason: SyncConflictReason? = null

        SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
            known = mapOf("a.mp3" to baseline),
            conflictResolver = {
                reason = it.reason
                SyncConflictDecision(SyncConflictChoice.KEEP_TARGET)
            },
        )

        assertEquals(SyncConflictReason.TARGET_CHANGED, reason)
    }

    @Test
    fun applyToAllAsksOnlyOnce() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "local-a", "b.mp3" to "local-b"))
        val remote = FakeTree(mapOf("a.mp3" to "nas-a", "b.mp3" to "nas-b"))
        var asked = 0

        SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
            known = emptyMap(),
            conflictResolver = {
                asked++
                SyncConflictDecision(SyncConflictChoice.OVERWRITE, applyToAll = true)
            },
        )

        assertEquals(1, asked)
        assertEquals("local-a", remote.files["a.mp3"])
        assertEquals("local-b", remote.files["b.mp3"])
    }

    @Test
    fun progressReportsFileCounts() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a", "b.mp3" to "bb"))
        val remote = FakeTree(emptyMap())
        val events = mutableListOf<SyncProgress>()

        SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = true,
            known = emptyMap(),
            onProgress = { events += it },
        )

        val finalizing = events.last { it.phase == SyncPhase.FINALIZING }
        assertEquals(2, finalizing.total)
        assertEquals(2, finalizing.completed)
        assertEquals(2, finalizing.uploaded)
        assertTrue(events.any { it.phase == SyncPhase.LISTING })
    }

    @Test
    fun uploadedFileDoesNotReuploadOnNextRunWhenServerReportsEtag() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "a"))
        val remote = FakeTree(emptyMap()) { path -> "\"etag-${path.hashCode()}\"" }

        val first = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = true,
            known = emptyMap(),
        )
        assertEquals(1, first.report.uploaded)

        val second = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
            known = first.files.associateBy { it.relativePath },
        )

        assertEquals(0, second.report.uploaded)
        assertEquals(1, second.report.skipped)
    }

    @Test
    fun downloadedFileDoesNotRedownloadOnNextRun() = runTest {
        val local = FakeTree(emptyMap())
        val remote = FakeTree(mapOf("new.mp3" to "payload"))

        val first = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.REMOTE_TO_LOCAL,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
            known = emptyMap(),
        )
        assertEquals(1, first.report.downloaded)

        val second = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.REMOTE_TO_LOCAL,
            deletePolicy = SyncDeletePolicy.KEEP,
            firstSync = false,
            known = first.files.associateBy { it.relativePath },
        )

        assertEquals(0, second.report.downloaded)
        assertEquals(1, second.report.skipped)
    }

    @Test
    fun baselinePrefixKeepsSubfolderStatesSeparate() = runTest {
        val localA = FakeTree(mapOf("song.mp3" to "a"))
        val remoteA = FakeTree(mapOf("song.mp3" to "a"))
        val localB = FakeTree(mapOf("song.mp3" to "b"))
        val remoteB = FakeTree(mapOf("song.mp3" to "b"))

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(
                mount(localA, remoteA, prefix = "A/"),
                mount(localB, remoteB, prefix = "B/"),
            ),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            known = mapOf(
                "A/song.mp3" to state("song.mp3", localA, remoteA).copy(relativePath = "A/song.mp3"),
                "B/song.mp3" to state("song.mp3", localB, remoteB).copy(relativePath = "B/song.mp3"),
            ),
        )

        assertEquals(0, result.report.uploaded)
        assertEquals(2, result.report.skipped)
        assertEquals(setOf("A/song.mp3", "B/song.mp3"), result.files.map { it.relativePath }.toSet())
    }

    @Test
    fun mergedTreeUsesFirstFolderAndWarnsOnDuplicates() = runTest {
        val first = FakeTree(mapOf("same.mp3" to "first", "only-first.mp3" to "1"))
        val second = FakeTree(mapOf("same.mp3" to "second", "only-second.mp3" to "2"))
        val merged = MergedSyncTree(
            listOf(
                MergedSyncTree.Root("first", first),
                MergedSyncTree.Root("second", second),
            ),
        )

        val files = merged.list()

        assertEquals(3, files.size)
        assertEquals(listOf("same.mp3"), merged.duplicatePaths())
        assertEquals("first", merged.openRead("same.mp3").use { it.readBytes().decodeToString() })
        assertEquals("2", merged.openRead("only-second.mp3").use { it.readBytes().decodeToString() })
    }

    @Test
    fun freeLocalSpaceDeletesLocalAfterUpload() = runTest {
        val local = FakeTree(mapOf("a.mp3" to "aaaa"))
        val remote = FakeTree(emptyMap())

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            freeLocalSpace = true,
            known = emptyMap(),
        )

        assertEquals(1, result.report.uploaded)
        assertEquals(1, result.report.freedLocal)
        assertEquals(4L, result.report.freedBytes)
        assertFalse("上传成功后本机源文件应被删除", local.files.containsKey("a.mp3"))
        assertEquals("aaaa", remote.files["a.mp3"])
    }

    @Test
    fun freeLocalSpaceDoesNotDeleteRemoteWhenLocalWasFreed() = runTest {
        val local = FakeTree(emptyMap())
        val remote = FakeTree(mapOf("a.mp3" to "aaaa"))
        val baseline = state("a.mp3", local, remote)

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            freeLocalSpace = true,
            known = mapOf("a.mp3" to baseline),
        )

        assertEquals(0, result.report.uploaded)
        assertEquals(0, result.report.deletedRemote)
        assertTrue("本机已释放的文件不能在 NAS 上被镜像删除", remote.files.containsKey("a.mp3"))
        // 基线保留，后续同步仍按“已同步”处理而不是当成新文件。
        assertEquals(listOf("a.mp3"), result.files.map { it.relativePath })
    }

    @Test
    fun withoutFreeLocalSpaceMirrorStillDeletesRemote() = runTest {
        val local = FakeTree(emptyMap())
        val remote = FakeTree(mapOf("a.mp3" to "aaaa"))

        val result = SyncEngine.sync(
            pairId = 1,
            mounts = listOf(mount(local, remote)),
            direction = SyncDirection.LOCAL_TO_REMOTE,
            deletePolicy = SyncDeletePolicy.MIRROR,
            firstSync = false,
            known = mapOf("a.mp3" to state("a.mp3", local, remote)),
        )

        assertEquals(1, result.report.deletedRemote)
        assertFalse(remote.files.containsKey("a.mp3"))
    }

    private fun mount(
        local: FakeTree,
        remote: FakeTree,
        prefix: String = "",
    ): SyncMount = SyncMount(
        localRoot = "/local",
        remoteRoot = "/remote",
        local = local,
        remote = remote,
        baselinePrefix = prefix,
    )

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
        private val etagFor: (String) -> String? = { null },
    ) : SyncTree {
        val files: MutableMap<String, String> = initial.toMutableMap()
        private val modified: MutableMap<String, Long> = mutableMapOf()

        override suspend fun list(): List<SyncFileInfo> = files.keys.map { path ->
            SyncFileInfo(
                relativePath = path,
                size = files.getValue(path).length.toLong(),
                modifiedSeconds = modified[path] ?: 0,
                etag = etagFor(path),
            )
        }

        override suspend fun openRead(relativePath: String): InputStream =
            ByteArrayInputStream(files.getValue(relativePath).toByteArray())

        override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo {
            files[relativePath] = input.readBytes().decodeToString()
            val stamp = 1_700_000_000L + files.size
            modified[relativePath] = stamp
            return SyncFileInfo(
                relativePath = relativePath,
                size = files.getValue(relativePath).length.toLong(),
                modifiedSeconds = stamp,
                etag = etagFor(relativePath),
            )
        }

        override suspend fun delete(relativePath: String) {
            files.remove(relativePath)
        }
    }
}
