package com.clindsay94.remex.screenmirror

/**
 * Builds one binary `/ws/phone-screen` message: the 28-byte `RPXF` header and one Annex B access
 * unit. The layout is the cross-unit contract in `docs/specs/phone-window-contract.md`; the PC reads
 * it with `PhoneFrameEnvelope` in remex.core, so both sides change together.
 */
object PhoneFrameEnvelopeWriter {
    const val HEADER_SIZE = 28
    const val VERSION = 1
    const val CODEC_H264 = 1
    const val FLAG_KEYFRAME = 0x01

    // "RDXF" and "RDXC" belong to the PC's own stream and are never reused here.
    private val MAGIC = byteArrayOf('R'.code.toByte(), 'P'.code.toByte(), 'X'.code.toByte(), 'F'.code.toByte())

    fun wrap(accessUnit: ByteArray, streamSerial: Long, sequence: Long, keyFrame: Boolean): ByteArray {
        val out = ByteArray(HEADER_SIZE + accessUnit.size)
        MAGIC.copyInto(out, 0)
        out[4] = VERSION.toByte()
        out[5] = CODEC_H264.toByte()
        out[6] = (if (keyFrame) FLAG_KEYFRAME else 0).toByte()
        out[7] = 0
        writeLongLe(out, 8, streamSerial)
        writeLongLe(out, 16, sequence)
        writeIntLe(out, 24, accessUnit.size)
        accessUnit.copyInto(out, HEADER_SIZE)
        return out
    }

    private fun writeLongLe(target: ByteArray, offset: Int, value: Long) {
        for (i in 0 until 8) {
            target[offset + i] = (value ushr (8 * i)).toByte()
        }
    }

    private fun writeIntLe(target: ByteArray, offset: Int, value: Int) {
        for (i in 0 until 4) {
            target[offset + i] = (value ushr (8 * i)).toByte()
        }
    }
}
