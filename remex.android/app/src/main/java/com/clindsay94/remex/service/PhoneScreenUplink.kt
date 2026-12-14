package com.clindsay94.remex.service

import android.content.Context
import android.util.Log
import com.clindsay94.remex.screenmirror.MirrorFrameQueue
import com.clindsay94.remex.screenmirror.PhoneScreenInbound
import com.clindsay94.remex.screenmirror.parsePhoneScreen
import com.clindsay94.remex.security.PinnedHostStore
import java.net.URLEncoder
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.Base64
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import javax.net.ssl.SSLContext
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString
import org.json.JSONObject

internal enum class UplinkRefusal { BLANK_HOST, BLANK_TOKEN, MISSING_PIN }

/** Why the uplink must not dial at all, or null. Checked before any socket exists (plan B-T3). */
internal fun uplinkPreflight(host: String, token: String, pin: String?): UplinkRefusal? =
    when {
        host.isBlank() -> UplinkRefusal.BLANK_HOST
        token.isBlank() -> UplinkRefusal.BLANK_TOKEN
        pin.isNullOrBlank() -> UplinkRefusal.MISSING_PIN
        else -> null
    }

/** `clientId` and `token` only: the host rejects anything it does not expect on this socket. */
internal fun phoneScreenUplinkUrl(target: ChannelTarget, token: String): String =
    "wss://${target.host}:${target.port}/ws/phone-screen?clientId=" +
        URLEncoder.encode(target.clientId, "UTF-8") +
        "&token=" +
        URLEncoder.encode(token, "UTF-8")

/** The `reconnect_proof` answering [challengeText], or null when it is not a `reconnect_challenge`. */
internal fun reconnectProofFor(challengeText: String, clientId: String, reconnectSecret: String): String? {
    val challenge = JSONObject(challengeText)
    if (challenge.optString("type") != "reconnect_challenge") return null
    val nonce = challenge.getJSONObject("reconnectChallenge").getString("nonce")
    val mac = Mac.getInstance("HmacSHA256")
    mac.init(SecretKeySpec(Base64.getDecoder().decode(reconnectSecret), "HmacSHA256"))
    val proofHmac = Base64.getEncoder().encodeToString(mac.doFinal(Base64.getDecoder().decode(nonce)))
    return JSONObject()
        .put("type", "reconnect_proof")
        .put("protocolVersion", 2)
        .put("clientId", clientId)
        .put("reconnectProof", JSONObject().put("proofHmac", proofHmac).put("clientId", clientId))
        .toString()
}

/** The slice of an OkHttp [WebSocket] the uplink uses, so the pump gate is testable. */
internal interface UplinkSocket {
    fun send(text: String): Boolean

    fun send(bytes: ByteArray): Boolean

    fun queueSize(): Long

    fun close(code: Int, reason: String)
}

internal interface UplinkSocketListener {
    fun onText(socket: UplinkSocket, text: String)

    fun onClosed()
}

internal interface UplinkConnector {
    suspend fun pin(context: Context, host: String): String?

    suspend fun reconnectSecret(context: Context, spkiHash: String, host: String): String?

    fun open(url: String, pin: String, listener: UplinkSocketListener): UplinkSocket?
}

/** The real connector: the same pinning and OkHttp setup as `/ws/files`. */
internal object OkHttpUplinkConnector : UplinkConnector {
    private const val TAG = "PhoneScreenUplink"

    override suspend fun pin(context: Context, host: String): String? = PinnedHostStore.getPin(context, host)

    // SPKI alias first, address alias as the legacy fallback (docs/REGRESSION-GUARDS.md, RemEx-6bfyt).
    override suspend fun reconnectSecret(context: Context, spkiHash: String, host: String): String? =
        resolveReconnectSecret(spkiHash, host) { PinnedHostStore.getReconnectSecret(context, it) }

    override fun open(url: String, pin: String, listener: UplinkSocketListener): UplinkSocket? {
        val trustManager =
            try {
                SpkiPinningTrustManager(pin, "/ws/phone-screen")
            } catch (e: Exception) {
                Log.e(TAG, "Invalid SPKI pin; refusing to connect", e)
                return null
            }
        val sslContext = SSLContext.getInstance("TLS")
        sslContext.init(null, arrayOf<javax.net.ssl.TrustManager>(trustManager), SecureRandom())
        val client =
            OkHttpClient.Builder()
                .sslSocketFactory(sslContext.socketFactory, trustManager)
                .hostnameVerifier { _, session ->
                    // Identity is the pinned SPKI, not a DNS name, exactly as on /ws/files.
                    try {
                        val leaf = session.peerCertificates.firstOrNull() as? X509Certificate
                        leaf != null && trustManager.matchesPin(leaf)
                    } catch (e: Exception) {
                        false
                    }
                }
                .pingInterval(10, TimeUnit.SECONDS)
                .connectTimeout(15, TimeUnit.SECONDS)
                .readTimeout(0, TimeUnit.MILLISECONDS)
                .build()

        val okListener =
            object : WebSocketListener() {
                override fun onMessage(webSocket: WebSocket, text: String) {
                    listener.onText(OkHttpUplinkSocket(webSocket), text)
                }

                override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                    // Nothing binary flows PC -> phone on this socket.
                }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(code, null)
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    listener.onClosed()
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    Log.w(TAG, "/ws/phone-screen failure: ${t.message} (http=${response?.code})")
                    listener.onClosed()
                }
            }
        val webSocket = client.newWebSocket(Request.Builder().url(url).build(), okListener)
        client.dispatcher.executorService.shutdown()
        return OkHttpUplinkSocket(webSocket)
    }

    private class OkHttpUplinkSocket(private val webSocket: WebSocket) : UplinkSocket {
        override fun send(text: String): Boolean = webSocket.send(text)

        override fun send(bytes: ByteArray): Boolean = webSocket.send(bytes.toByteString())

        override fun queueSize(): Long = webSocket.queueSize()

        override fun close(code: Int, reason: String) {
            webSocket.close(code, reason)
        }
    }
}

/**
 * The phone-opened `/ws/phone-screen` socket (spec §3, plan B-T3): RPXF frames and `phone_screen_meta`
 * up, `phone_screen_keyframe` / `phone_screen_tune` down. One per session and never reconnected: a
 * closed uplink ends the session through [onClosed].
 */
internal class PhoneScreenUplink(private val connector: UplinkConnector = OkHttpUplinkConnector) {
    @Volatile var onText: (PhoneScreenInbound) -> Unit = {}

    @Volatile var onClosed: () -> Unit = {}

    @Volatile private var socket: UplinkSocket? = null

    @Volatile private var ready = false

    private val ended = AtomicBoolean(false)

    /** True once the reconnect proof is on the wire; only then may anything else be sent. */
    suspend fun connect(context: Context, target: ChannelTarget, token: String): Boolean {
        val pin = connector.pin(context, target.host)
        val refusal = uplinkPreflight(target.host, token, pin)
        if (refusal != null) {
            Log.w(TAG, "Refusing /ws/phone-screen connect: $refusal")
            return false
        }
        val secret = connector.reconnectSecret(context, pin!!, target.host)
        if (secret.isNullOrBlank()) {
            Log.e(TAG, "No stored reconnect secret for ${target.host}; refusing /ws/phone-screen connect")
            return false
        }

        val opened = CompletableDeferred<Boolean>()
        val listener =
            object : UplinkSocketListener {
                override fun onText(socket: UplinkSocket, text: String) {
                    if (ready) {
                        // The largest legitimate frame is a 4096-unit text input; anything bigger is not parsed.
                        if (text.length > INBOUND_TEXT_MAX_BYTES || text.toByteArray(Charsets.UTF_8).size > INBOUND_TEXT_MAX_BYTES) {
                            Log.w(TAG, "Dropping a ${text.length}-character /ws/phone-screen text frame over the limit")
                            return
                        }
                        this@PhoneScreenUplink.onText(parsePhoneScreen(text))
                        return
                    }
                    val proof =
                        try {
                            reconnectProofFor(text, target.clientId, secret)
                        } catch (e: Exception) {
                            Log.e(TAG, "Failed to answer /ws/phone-screen reconnect challenge; closing", e)
                            opened.complete(false)
                            socket.close(1008, "bad reconnect challenge")
                            return
                        }
                    if (proof == null) return
                    socket.send(proof)
                    this@PhoneScreenUplink.socket = socket
                    ready = true
                    opened.complete(true)
                }

                override fun onClosed() {
                    opened.complete(false)
                    ready = false
                    if (ended.compareAndSet(false, true)) this@PhoneScreenUplink.onClosed()
                }
            }

        val opening = connector.open(phoneScreenUplinkUrl(target, token), pin, listener) ?: return false
        socket = opening
        val ok = withTimeoutOrNull(HANDSHAKE_TIMEOUT_MS) { opened.await() } ?: false
        if (!ok) close()
        return ok
    }

    fun sendMeta(json: String): Boolean {
        val current = socket
        return ready && current != null && current.send(json)
    }

    /**
     * Hands queued frames to OkHttp while its own buffer is under [SOCKET_QUEUE_LIMIT_BYTES]. OkHttp's
     * `send` never blocks, so without this gate a slow link buffers until OkHttp kills the socket;
     * held frames wait in [queue], whose overflow drops and asks for a keyframe instead.
     */
    fun pump(queue: MirrorFrameQueue) {
        val current = socket ?: return
        while (ready && current.queueSize() < SOCKET_QUEUE_LIMIT_BYTES) {
            val frame = queue.poll() ?: return
            if (!current.send(frame)) return
        }
    }

    /** Local close: does not report [onClosed], the caller is already ending the session. */
    fun close() {
        ended.set(true)
        ready = false
        val current = socket
        socket = null
        try {
            current?.close(1000, "done")
        } catch (e: Exception) {
            // best-effort
        }
    }

    companion object {
        private const val TAG = "PhoneScreenUplink"
        const val SOCKET_QUEUE_LIMIT_BYTES = 256L * 1024
        const val INBOUND_TEXT_MAX_BYTES = 16 * 1024
        private const val HANDSHAKE_TIMEOUT_MS = 20_000L
    }
}
