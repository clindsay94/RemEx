package com.clindsay94.remex.ui

import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The block countdown is drawn where the block error is shown, and only one place writes each error. */
class PairingBlockWiringGuardTest {
    private fun source(relative: String): String {
        val path = "java/com/clindsay94/remex/$relative"
        val text = (File("src/main/$path").takeIf { it.isFile } ?: File("app/src/main/$path")).readText()
        assertTrue("scanned an empty file: $relative", text.isNotEmpty())
        return text
    }

    private fun count(text: String, needle: String) = text.split(needle).size - 1

    @Test
    fun `the manager emits connection errors from one place and routes both inline failures through the block`() {
        val text = source("RemexClientManager.kt")
        assertTrue("the emit helper was not found", text.contains("private fun emitConnectionError("))
        assertEquals(1, count(text, "_connectionError.tryEmit("))
        assertEquals(2, count(text, "emitInlinePairingFailure(context, failure)"))
    }

    @Test
    fun `the connection view model writes its error from one place`() {
        val text = source("ui/screens/ConnectionViewModel.kt")
        assertTrue("the writer was not found", text.contains("private fun setConnectionError("))
        assertEquals(1, count(text, "_connectionError.value ="))
        assertEquals(1, count(text, "RemexClientManager.pairingBlockedUntil.value"))
    }

    @Test
    fun `every screen that shows a pairing error draws the countdown`() {
        for (file in listOf("ui/screens/PairingScreen.kt", "ui/screens/ConnectionScreen.kt", "ui/screens/HomeScreen.kt"))
            assertTrue("$file does not draw the countdown", count(source(file), "PairingBlockCountdown(") >= 1)
    }

    @Test
    fun `the Try again button calls retryPairing`() {
        val text = source("ui/screens/PairingScreen.kt")
        val start = text.indexOf("onTryAgain = {")
        assertTrue("the Try again wiring was not found", start >= 0)
        assertTrue(text.substring(start, start + 200).contains("viewModel.retryPairing(context)"))
        assertTrue("the button does not use onTryAgain", text.contains("onClick = onTryAgain"))
    }
}
