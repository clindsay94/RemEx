package com.clindsay94.remex

import com.clindsay94.remex.ui.screens.showsStreamContent
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * A stopped stream's error must reach the screen (RemEx-vvzv5).
 *
 * The active codec stays "H264" after a stream ends, and the video area was chosen on the codec alone,
 * so once any H.264 stream had run the idle panel - the only place the error text and Start are drawn -
 * never rendered again. The PC's "stopped the screen view" was set and never seen.
 */
class StreamContentChoiceTest {

    @Test
    fun `an H264 stream that stopped with an error shows the panel, not the video area`() {
        // THE BUG: this returned true.
        assertFalse(showsStreamContent(isH264 = true, hasFrame = false, isStreaming = false, hasError = true))
        assertFalse(showsStreamContent(isH264 = false, hasFrame = true, isStreaming = false, hasError = true))
    }

    @Test
    fun `a live stream keeps its video even while an error is shown`() {
        // A connect-failure retry keeps its explanation up while it streams again; tearing the
        // surface down for it would cost a decoder rebuild.
        assertTrue(showsStreamContent(isH264 = true, hasFrame = false, isStreaming = true, hasError = true))
        assertTrue(showsStreamContent(isH264 = true, hasFrame = false, isStreaming = true, hasError = false))
    }

    @Test
    fun `without an error the old choice is unchanged`() {
        assertTrue(showsStreamContent(isH264 = true, hasFrame = false, isStreaming = false, hasError = false))
        assertTrue(showsStreamContent(isH264 = false, hasFrame = true, isStreaming = false, hasError = false))
        assertFalse(showsStreamContent(isH264 = false, hasFrame = false, isStreaming = false, hasError = false))
    }
}
