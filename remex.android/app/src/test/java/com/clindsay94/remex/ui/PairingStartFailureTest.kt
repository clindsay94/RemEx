package com.clindsay94.remex.ui

import android.content.Context
import com.clindsay94.remex.R
import com.clindsay94.remex.ui.screens.PairingNative
import com.clindsay94.remex.ui.screens.PairingViewModel
import com.clindsay94.remex.ui.screens.canSubmitPin
import java.io.File
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.mockito.kotlin.any
import org.mockito.kotlin.doAnswer
import org.mockito.kotlin.mock

/**
 * A failed pairing start keeps its message up, offers only Cancel and is not restarted on its own;
 * a wrong PIN on the pairing screen says so (RemEx-ctcxv.27). Driven through the real entry points.
 */
@OptIn(ExperimentalCoroutinesApi::class)
class PairingStartFailureTest {
    private val dispatcher = StandardTestDispatcher()
    private val context: Context = mock { on { getString(any()) } doAnswer { "text-${it.arguments[0]}" } }

    private class FakeNative(
        var startResult: String? = "OK",
        var startHangs: Boolean = false,
        var submitResult: String? = null,
    ) : PairingNative {
        var startCalls = 0

        override suspend fun start(hostUrl: String, clientName: String, clientVersion: String, clientId: String): String? {
            startCalls++
            if (startHangs) awaitCancellation()
            return startResult
        }

        override suspend fun submit(pin: String): String? = submitResult

        override suspend fun fetchPin(): String? = null
    }

    @Before
    fun setUp() = Dispatchers.setMain(dispatcher)

    @After
    fun tearDown() = Dispatchers.resetMain()

    private fun text(id: Int) = "text-$id"

    private fun TestScope.start(vm: PairingViewModel) {
        vm.startPairing(context, "wss://pc:5005", "Phone", "4.0.0", "client", allowAutoPin = false)
        advanceUntilIdle()
    }

    private fun assertDeadWith(vm: PairingViewModel, messageId: Int) {
        val state = vm.uiState.value
        assertFalse(state.isLoading)
        assertTrue("the session is dead", state.sessionDead)
        assertEquals(text(messageId), state.pairingError)
        assertFalse("only Cancel is offered", canSubmitPin("123456", state))
    }

    @Test
    fun `a refused start keeps its message and offers only Cancel`() = runTest(dispatcher) {
        val vm = PairingViewModel(FakeNative(startResult = "ERROR: PAIR_REFUSED: x"))
        start(vm)
        assertDeadWith(vm, R.string.pairing_error_refused)
    }

    @Test
    fun `a blank start result is dead too`() = runTest(dispatcher) {
        val vm = PairingViewModel(FakeNative(startResult = ""))
        start(vm)
        assertDeadWith(vm, R.string.pairing_error_reach_failed)
    }

    @Test
    fun `a start that timed out is dead too`() = runTest(dispatcher) {
        val vm = PairingViewModel(FakeNative(startHangs = true))
        vm.startPairing(context, "wss://pc:5005", "Phone", "4.0.0", "client", allowAutoPin = false)
        advanceTimeBy(95_001)
        assertDeadWith(vm, R.string.pairing_error_timeout)
    }

    @Test
    fun `a failed start is not restarted until the user asks`() = runTest(dispatcher) {
        for (fake in listOf(FakeNative(startResult = "ERROR: PAIR_REFUSED: x"), FakeNative(startResult = ""), FakeNative(startHangs = true))) {
            val vm = PairingViewModel(fake)
            start(vm)
            assertEquals(1, fake.startCalls)

            start(vm)
            assertEquals("a re-run of the start effect sends no new request", 1, fake.startCalls)
            assertFalse(vm.mayStartPairing())

            vm.resetPairingState()
            assertTrue(vm.mayStartPairing())
        }
    }

    @Test
    fun `a wrong PIN says so in its own words on the pairing screen`() = runTest(dispatcher) {
        val vm = PairingViewModel(FakeNative(startResult = "OK", submitResult = "ERROR: PIN_REJECTED: x"))
        start(vm)
        vm.submitPin(context, "pc", 5005, "123456") { _, _, _ -> }
        assertDeadWith(vm, R.string.pairing_error_wrong_pin)
    }

    @Test
    fun `the Submit button takes its enabled state from the shared predicate`() {
        val relative = "java/com/clindsay94/remex/ui/screens/PairingScreen.kt"
        val source = (File("src/main/$relative").takeIf { it.isFile } ?: File("app/src/main/$relative")).readText()
        assertTrue("scanned an empty file", source.isNotEmpty())
        val start = source.indexOf("onClick = onSubmitPin")
        assertTrue("the Submit button was not found", start >= 0)
        val button = source.substring(start, source.indexOf("shapes =", start))
        assertTrue("Submit must use canSubmitPin", button.contains("enabled = canSubmitPin(pin, state)"))
    }
}
