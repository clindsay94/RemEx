package com.clindsay94.remex.service

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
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

    // Source tripwires (house style, see SplashGyroLifecycleTest): going back to one enqueue per
    // file, or enqueueing on Main, changes no output, only the cost.
    @Test
    fun folderAndSendToPc_enqueueOneBatchOnIo() {
        val vm = source("src/main/java/com/clindsay94/remex/ui/screens/FileTransferViewModel.kt")
        for (name in listOf("uploadFolderFromTree", "sendToPc")) {
            val body = functionBody(vm, name)
            assertFalse("$name must not enqueue per file", body.contains("FileTransferEngine.enqueueUpload("))
            val call = body.indexOf("FileTransferEngine.enqueueUploads(")
            assertTrue("$name must call enqueueUploads", call >= 0)
            val io = body.lastIndexOf("withContext(Dispatchers.IO) {", call)
            assertTrue("$name must call enqueueUploads inside withContext(Dispatchers.IO)", io >= 0)
            var depth = 1
            for (c in body.substring(io + "withContext(Dispatchers.IO) {".length, call)) {
                if (c == '{') depth++
                if (c == '}') depth--
                assertTrue("$name's IO block closes before enqueueUploads", depth > 0)
            }
        }
    }

    @Test
    fun enqueueUploads_writesTheQueueOnce() {
        val engine = source("src/main/java/com/clindsay94/remex/service/FileTransferEngine.kt")
        val body = functionBody(engine, "enqueueUploads")
        assertEquals(1, Regex("""controller\.enqueue\(""").findAll(body).count())
        assertTrue("the whole batch goes in one call", body.contains("controller.enqueue(transfers)"))
    }

    private fun source(relative: String): String {
        val candidates = listOf(java.io.File(relative), java.io.File("app/$relative"))
        val file = candidates.firstOrNull { it.isFile }
        assertTrue("$relative not found - tried " + candidates.joinToString { it.path }, file != null)
        return file!!.readText()
    }

    private fun functionBody(text: String, name: String): String {
        val start = text.indexOf("fun $name(")
        assertTrue("fun $name not found", start >= 0)
        val next = Regex("""\n    (private |internal )?(suspend )?fun """).find(text, start + 1)
        return text.substring(start, next?.range?.first ?: text.length)
    }
}
