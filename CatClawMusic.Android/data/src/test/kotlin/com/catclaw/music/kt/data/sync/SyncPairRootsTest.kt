package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class SyncPairRootsTest {

    @Test
    fun legacySingleRootIsStillRead() {
        val pair = pair(localRootUri = "/storage/emulated/0/Music", localRoots = "")

        assertEquals(listOf("/storage/emulated/0/Music"), pair.rootPaths())
    }

    @Test
    fun multipleRootsRoundTrip() {
        val pair = pair(localRootUri = "").withRootPaths(
            listOf("/storage/emulated/0/Music", "/storage/emulated/0/Download", "/sdcard/Recordings"),
        )

        assertEquals("/storage/emulated/0/Music", pair.localRootUri)
        assertEquals(
            listOf("/storage/emulated/0/Music", "/storage/emulated/0/Download", "/sdcard/Recordings"),
            pair.rootPaths(),
        )
    }

    @Test
    fun blankAndDuplicateRootsAreDropped() {
        val pair = pair(localRootUri = "").withRootPaths(
            listOf(" /a ", "", "/a", "/b"),
        )

        assertEquals(listOf("/a", "/b"), pair.rootPaths())
    }

    @Test
    fun subfolderNamesAreStableAndUnique() {
        val names = uniqueSubfolderNames(
            listOf("/storage/emulated/0/Music", "/sdcard/Music", "/storage/emulated/0/Download"),
        )

        assertEquals(listOf("Music", "Music (2)", "Download"), names)
    }

    @Test
    fun remotePathJoiningKeepsSingleLeadingSlash() {
        assertEquals("/Music/Music", joinRemotePath("/Music", "Music"))
        assertEquals("/Music", joinRemotePath("/Music/", ""))
        assertEquals("/A/B", joinRemotePath("/", "A/B"))
        assertTrue(joinRemotePath("", "A").startsWith("/"))
    }

    private fun pair(localRootUri: String, localRoots: String = ""): SyncPairEntity =
        SyncPairEntity(
            name = "test",
            connectionId = 1,
            localRootUri = localRootUri,
            localRoots = localRoots,
            remoteRootPath = "/Music",
        )
}
