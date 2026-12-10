package com.clindsay94.remex.service

import android.content.Context
import java.util.Base64

internal class FakeUplinkSocket : UplinkSocket {
    val texts = mutableListOf<String>()
    val binaries = mutableListOf<ByteArray>()
    var queued = 0L
    var closedWith: Int? = null

    override fun send(text: String): Boolean {
        texts += text
        return true
    }

    override fun send(bytes: ByteArray): Boolean {
        binaries += bytes
        return true
    }

    override fun queueSize(): Long = queued

    override fun close(code: Int, reason: String) {
        closedWith = code
    }
}

internal class FakeUplinkConnector(
    private val pin: String? = "c3BraQ==",
    private val secret: String? = Base64.getEncoder().encodeToString(ByteArray(32) { it.toByte() }),
    private val answerChallenge: Boolean = true,
) : UplinkConnector {
    val opened = mutableListOf<String>()
    val socket = FakeUplinkSocket()
    var listener: UplinkSocketListener? = null

    override suspend fun pin(context: Context, host: String): String? = pin

    override suspend fun reconnectSecret(context: Context, spkiHash: String, host: String): String? = secret

    override fun open(url: String, pin: String, listener: UplinkSocketListener): UplinkSocket {
        opened += url
        this.listener = listener
        if (answerChallenge) {
            val nonce = Base64.getEncoder().encodeToString(ByteArray(16) { 7 })
            listener.onText(socket, """{"type":"reconnect_challenge","reconnectChallenge":{"nonce":"$nonce"}}""")
        }
        return socket
    }
}
