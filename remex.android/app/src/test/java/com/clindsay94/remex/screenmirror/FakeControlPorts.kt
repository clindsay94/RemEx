package com.clindsay94.remex.screenmirror

import kotlinx.coroutines.CompletableDeferred

class FakeControlPorts : ControlPorts {
    var mayControl = true
    var locked = false
    var connected = true
    var typing = true
    var display = 1000 to 2000
    var switchReads = 0
    var reportedFor: (String) -> MirrorCapabilities = { MirrorCapabilities(control = true, typing = true) }

    /** Every command handed to [perform], in the order it started. */
    val performed = mutableListOf<ControlCommand>()
    var finished = 0

    /** When set, [perform] suspends until the test completes it, like a gesture still on screen. */
    var holdNext: CompletableDeferred<Boolean>? = null

    override suspend fun pcMayControl(): Boolean {
        switchReads++
        return mayControl
    }

    override fun reported(sessionId: String) = reportedFor(sessionId)

    override fun isLocked() = locked

    override fun serviceConnected() = connected

    override fun typingReady() = typing

    override fun displaySize() = display

    override suspend fun perform(command: ControlCommand): Boolean {
        performed += command
        val hold = holdNext
        holdNext = null
        val result = hold?.await() ?: true
        finished++
        return result
    }

    var touchReleases = 0

    override suspend fun releaseTouch() {
        touchReleases++
    }
}
