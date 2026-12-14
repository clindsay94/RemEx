package com.clindsay94.remex.ui

import android.content.Context
import com.clindsay94.remex.R
import com.clindsay94.remex.ui.screens.PairingNative
import com.clindsay94.remex.ui.screens.PairingViewModel
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.mockito.kotlin.any
import org.mockito.kotlin.doAnswer
import org.mockito.kotlin.mock

/** A block from start or submit shows its message and deadline; Try again starts one attempt per press. */
@OptIn(ExperimentalCoroutinesApi::class)
class PairingBlockedFlowTest {
    private val dispatcher = StandardTestDispatcher()
    private val context: Context = mock { on { getString(any()) } doAnswer { "text-${it.arguments[0]}" } }

    private class FakeNative(var startResult: String? = "OK", var submitResult: String? = null) : PairingNative {
        var startCalls = 0
        var gate: CompletableDeferred<Unit>? = null

        override suspend fun start(hostUrl: String, clientName: String, clientVersion: String, clientId: String): String? {
            startCalls++
            gate?.await()
            return startResult
        }

        override suspend fun submit(pin: String): String? = submitResult

        override suspend fun fetchPin(): String? = null
    }

    @Before
    fun setUp() = Dispatchers.setMain(dispatcher)

    @After
    fun tearDown() = Dispatchers.resetMain()

    private fun TestScope.start(vm: PairingViewModel) {
        vm.startPairing(context, "wss://pc:5005", "Phone", "4.0.0", "client", allowAutoPin = false)
        advanceUntilIdle()
    }

    private fun assertBlocked(vm: PairingViewModel) {
        val state = vm.uiState.value
        assertTrue(state.sessionDead)
        assertEquals("text-${R.string.pairing_error_blocked}", state.pairingError)
        assertEquals(31_000L, state.blockedUntilElapsedMs)
    }

    @Test
    fun `a blocked start shows the block and its deadline`() = runTest(dispatcher) {
        val vm = PairingViewModel(FakeNative(startResult = "ERROR: PAIR_BLOCKED: 30")) { 1_000L }
        start(vm)
        assertBlocked(vm)
    }

    @Test
    fun `the wrong PIN that starts a block shows it at once`() = runTest(dispatcher) {
        val vm = PairingViewModel(FakeNative(submitResult = "ERROR: PAIR_BLOCKED: 30")) { 1_000L }
        start(vm)
        vm.submitPin(context, "pc", 5005, "123456") { _, _, _ -> }
        assertBlocked(vm)
    }

    @Test
    fun `Try again starts pairing once, and only when asked`() = runTest(dispatcher) {
        val native = FakeNative(startResult = "ERROR: PAIR_BLOCKED: 30")
        val vm = PairingViewModel(native) { 1_000L }
        start(vm)
        assertEquals(1, native.startCalls)

        advanceTimeBy(60_000)
        advanceUntilIdle()
        assertEquals("nothing starts pairing on its own", 1, native.startCalls)

        vm.retryPairing(context)
        advanceUntilIdle()
        assertEquals(2, native.startCalls)

        native.gate = CompletableDeferred()
        vm.retryPairing(context)
        vm.retryPairing(context)
        dispatcher.scheduler.runCurrent()
        assertEquals("a second press while starting adds nothing", 3, native.startCalls)
        native.gate!!.complete(Unit)
        advanceUntilIdle()

        native.gate = null
        native.startResult = "ERROR: PAIR_REFUSED: x"
        vm.retryPairing(context)
        advanceUntilIdle()
        assertEquals(4, native.startCalls)
        assertNull(vm.uiState.value.blockedUntilElapsedMs)
        vm.retryPairing(context)
        advanceUntilIdle()
        assertEquals("Try again does nothing when not blocked", 4, native.startCalls)
    }
}
