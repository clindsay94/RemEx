package com.clindsay94.remex.ui.splash

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The splash's 50 Hz rotation-sensor listener follows the lifecycle, not just composition
 * (RemEx-ctcxv.19). Pressing Home mid-splash pauses the frame clock, so the splash stays composed and
 * a composition-scoped listener kept the sensors powered for as long as the app sat in the background.
 *
 * A source tripwire like CursorShapeDecodeOffMainTest: nothing about the output changes, and proving
 * it at runtime needs a lifecycle-driven Compose host with a shadow SensorManager.
 */
class SplashGyroLifecycleTest {

    @Test
    fun `the parallax listener is registered on start and dropped on stop`() {
        val relative = "src/main/java/com/clindsay94/remex/ui/splash/LiveHandshakeSplash.kt"
        val candidates = listOf(java.io.File(relative), java.io.File("app/$relative"))
        val source = candidates.firstOrNull { it.isFile }
        assertTrue("LiveHandshakeSplash.kt not found - tried " + candidates.joinToString { it.path }, source != null)

        val text = source!!.readText().replace(Regex("\\s+"), " ")

        assertTrue(
            "parallax.start should run inside LifecycleStartEffect and stop in onStopOrDispose",
            Regex("""LifecycleStartEffect\(reduced\) \{ if \(!reduced\) parallax\.start\(context\) onStopOrDispose \{ parallax\.stop\(\) \} \}""")
                .containsMatchIn(text)
        )
        assertFalse(
            "a composition-only DisposableEffect must not own the sensor listener",
            text.contains("DisposableEffect(reduced) { if (!reduced) parallax.start(context)")
        )
    }
}
