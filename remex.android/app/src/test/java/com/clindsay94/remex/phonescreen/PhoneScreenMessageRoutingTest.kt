package com.clindsay94.remex.phonescreen

import com.clindsay94.remex.RemexClientManager
import java.io.File
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test

/**
 * `onPhoneScreenMessage` hands the whole envelope to `phoneScreenMessages` (plan A-T2, RemEx-lycq5).
 * The controller parses it; the JNI callback must never throw, so nothing is parsed here.
 */
class PhoneScreenMessageRoutingTest {
    private val request =
        """{"type":"phone_screen_request","protocolVersion":2,"phoneScreenRequest":{"requestId":"r-1","streamToken":"t","pcName":"Desk"}}"""

    @Test
    fun theCallbackEmitsTheRawEnvelope() =
        runBlocking {
            val seen = mutableListOf<String>()
            val job =
                launch(Dispatchers.Unconfined, start = CoroutineStart.UNDISPATCHED) {
                    RemexClientManager.phoneScreenMessages.collect { seen += it }
                }
            try {
                RemexClientManager.onPhoneScreenMessage(request)
                RemexClientManager.onPhoneScreenMessage("not json at all")
                assertEquals(listOf(request, "not json at all"), seen)
            } finally {
                job.cancel()
            }
        }

    @Test
    fun aNullPayloadIsIgnored() =
        runBlocking {
            val seen = mutableListOf<String>()
            val job =
                launch(Dispatchers.Unconfined, start = CoroutineStart.UNDISPATCHED) {
                    RemexClientManager.phoneScreenMessages.collect { seen += it }
                }
            try {
                RemexClientManager.onPhoneScreenMessage(null)
                RemexClientManager.onPhoneScreenMessage(request)
                assertEquals(listOf(request), seen)
            } finally {
                job.cancel()
            }
        }

    @Test
    fun theNativeRouterStillForwardsThePhoneScreenPrefix() {
        // The C# HostToClientRoutingTests is the authoritative guard; this reads the same router from
        // the Kotlin side so a phone-only run notices too. Skipped without the repo root.
        val root = System.getProperty("remex.repoRoot")?.let(::File)
        val router = root?.let { File(it, "remex.core/Native/AndroidNativeExports.cs") }
        assumeTrue(router != null && router.isFile)
        val source = router!!.readText()
        assertTrue(source.contains("StartsWith(\"phone_screen_\", StringComparison.Ordinal)"))
        assertTrue(source.contains("\"onPhoneScreenMessage\""))
    }
}
