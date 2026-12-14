package com.clindsay94.remex.service

import org.junit.Assert.assertEquals
import org.junit.Test

/** A folder upload becomes one batch of rows, in order, for a single queue write (RemEx-ctcxv.18). */
class UploadBatchTest {

    @Test
    fun requests_becomeUploadRows_inOrder_withTheirOwnIds() {
        val requests =
            (1..500).map {
                FileTransferEngine.UploadRequest("content://x/$it", "f$it.bin", it.toLong(), "docs", "Photos/sub$it")
            }

        val rows = FileTransferEngine.uploadTransfers(requests)

        assertEquals(500, rows.size)
        assertEquals(500, rows.map { it.id }.toSet().size)
        assertEquals(requests.map { it.localUri }, rows.map { it.localUri })
        assertEquals("Photos/sub7", rows[6].destRelativePath)
        assertEquals("f7.bin", rows[6].fileName)
        assertEquals(7L, rows[6].size)
        assertEquals("docs", rows[6].destRoot)
        assertEquals(setOf(FileTransferModes.UPLOAD), rows.map { it.mode }.toSet())
        assertEquals(setOf(TransferState.Queued), rows.map { it.state }.toSet())
    }
}
