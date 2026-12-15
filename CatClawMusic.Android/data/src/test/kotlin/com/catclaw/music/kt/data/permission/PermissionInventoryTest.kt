package com.catclaw.music.kt.data.permission

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** 权限页「快照 → 行」这一步的闸门：行序、状态映射、什么时候给"去授权" */
class PermissionInventoryTest {

    @Test
    fun `六行顺序固定，一项不多一项不少`() {
        val rows = PermissionInventory.rows(PermissionSnapshot(recordAudio = true, audio = true, manageStorage = false, overlay = true, notification = false, localNetwork = false))
        assertEquals(
            listOf(
                PermissionKind.RecordAudio,
                PermissionKind.Audio,
                PermissionKind.ManageStorage,
                PermissionKind.Overlay,
                PermissionKind.Notification,
                PermissionKind.LocalNetwork,
            ),
            rows.map { it.kind },
        )
        assertEquals(listOf(true, true, false, true, false, false), rows.map { it.granted })
    }

    @Test
    fun `只有未授予的行才给「去授权」`() {
        val rows = PermissionInventory.rows(PermissionSnapshot(recordAudio = true, audio = true, manageStorage = false, overlay = true, notification = false, localNetwork = false))
        assertEquals(listOf(false, false, true, false, true, true), rows.map { PermissionInventory.actionIsRequest(it) })
    }

    @Test
    fun `快照与行的对应取自 kind 而不是位置 —— 漏一项会立刻红`() {
        val all = PermissionSnapshot(true, true, true, true, true, true)
        PermissionInventory.ORDER.forEach {
            assertTrue(it.name, PermissionInventory.grantedOf(all, it))
        }
        // 逐项单独关掉，确认关的是它自己而不是别人
        PermissionInventory.ORDER.forEach { kind ->
            val off = PermissionSnapshot(
                recordAudio = kind != PermissionKind.RecordAudio,
                audio = kind != PermissionKind.Audio,
                manageStorage = kind != PermissionKind.ManageStorage,
                overlay = kind != PermissionKind.Overlay,
                notification = kind != PermissionKind.Notification,
                localNetwork = kind != PermissionKind.LocalNetwork,
            )
            assertFalse(kind.name, PermissionInventory.grantedOf(off, kind))
            assertEquals(
                1,
                PermissionInventory.rows(off).count { !it.granted },
            )
        }
    }
}
