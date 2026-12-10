package com.clindsay94.remex.ui.screens

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test

class ScreenShareOpenRequestsTest {
    @After
    fun clear() {
        ScreenShareOpenRequests.consume(null)
    }

    @Test
    fun unknownRequestId_opensNothing() {
        ScreenShareOpenRequests.offerRequestId("r-other")
        assertNull(ScreenShareOpenRequests.consume(pendingRequestId = "r1"))
        // A mismatch still uses the request up, so it cannot open a later prompt.
        assertNull(ScreenShareOpenRequests.consume(pendingRequestId = "r-other"))
    }

    @Test
    fun noPendingPrompt_opensNothing() {
        ScreenShareOpenRequests.offerRequestId("r1")
        assertNull(ScreenShareOpenRequests.consume(pendingRequestId = null))
    }

    @Test
    fun consumedOnce() {
        ScreenShareOpenRequests.offerRequestId("r1")
        assertEquals("r1", ScreenShareOpenRequests.consume(pendingRequestId = "r1"))
        assertNull(ScreenShareOpenRequests.consume(pendingRequestId = "r1"))
    }

    @Test
    fun blankOrOversizedId_isNotARequest() {
        assertFalse(ScreenShareOpenRequests.offerRequestId(" "))
        assertFalse(ScreenShareOpenRequests.offerRequestId("x".repeat(129)))
        assertNull(ScreenShareOpenRequests.pending.value)
    }
}
