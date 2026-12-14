package com.clindsay94.remex.ui

import android.content.Context
import com.clindsay94.remex.R
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.ui.screens.PairingErrors
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import org.mockito.kotlin.any
import org.mockito.kotlin.doAnswer
import org.mockito.kotlin.mock
import org.mockito.kotlin.whenever

/** On the inline path the block deadline is written only together with the block error. */
@OptIn(ExperimentalCoroutinesApi::class)
class InlinePairingBlockTest {
    private val context: Context =
            mock<Context> { on { getString(any()) } doAnswer { "text-${it.arguments[0]}" } }.also {
                whenever(it.applicationContext).thenReturn(it)
            }

    @Test
    fun `an inline block failure carries its deadline with its message`() = runTest(UnconfinedTestDispatcher()) {
        val seen = mutableListOf<String>()
        backgroundScope.launch { RemexClientManager.connectionError.collect { seen += it } }

        RemexClientManager.emitInlinePairingFailure(context, PairingErrors.parse("ERROR: PAIR_BLOCKED: 30"), 1_000L)
        assertEquals(31_000L, RemexClientManager.pairingBlockedUntil.value)
        assertEquals(listOf("text-${R.string.pairing_error_blocked}"), seen)

        RemexClientManager.emitInlinePairingFailure(context, PairingErrors.parse("ERROR: PAIR_REFUSED: x"), 1_000L)
        assertNull(RemexClientManager.pairingBlockedUntil.value)
        assertEquals("text-${R.string.pairing_error_refused}", seen.last())
    }
}
