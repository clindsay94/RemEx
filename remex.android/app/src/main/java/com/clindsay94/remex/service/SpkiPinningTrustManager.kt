package com.clindsay94.remex.service

import android.util.Base64
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.X509TrustManager

/**
 * X509TrustManager that accepts the host **iff** its leaf certificate's SPKI SHA-256 matches the
 * pin captured at pairing time. Normalizes an optional `sha256/` prefix so it accepts either the
 * raw base64 the native client stores or the OkHttp-style pin string.
 *
 * Shared by the phone-opened OkHttp sockets, `/ws/files` and `/ws/phone-screen`; [channel] only
 * names the socket in the refusal.
 */
internal class SpkiPinningTrustManager(pin: String, private val channel: String = "/ws/files") : X509TrustManager {
    private val expected: String = normalize(pin)

    init {
        require(expected.isNotBlank()) { "Empty SPKI pin" }
    }

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        // Server-only channel; never asked to verify a client cert.
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        val leaf =
            chain?.firstOrNull()
                ?: throw CertificateException("No server certificate presented.")
        if (!matchesPin(leaf)) {
            throw CertificateException(
                "Host SPKI pin mismatch on $channel — refusing connection."
            )
        }
    }

    /**
     * True iff [cert]'s SubjectPublicKeyInfo SHA-256 matches the pinned hash. Factored out of
     * checkServerTrusted so the hostname verifier can enforce the SAME pin — the peer identity
     * on this channel is the pinned SPKI, not a DNS name — replacing the ASI-flagged
     * unconditional trust-all verifier with a conditional one that can return false.
     */
    fun matchesPin(cert: X509Certificate): Boolean {
        val spki = MessageDigest.getInstance("SHA-256").digest(cert.publicKey.encoded)
        val actual = Base64.encodeToString(spki, Base64.NO_WRAP)
        return actual == expected
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

    private fun normalize(pin: String): String = pin.trim().removePrefix("sha256/").trim()
}
