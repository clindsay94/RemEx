package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test

class PhoneFrameEnvelopeWriterTest {
    @Test
    fun header_matchesGoldenBytes() {
        val accessUnit = byteArrayOf(0, 0, 0, 1, 0x65)

        val frame =
            PhoneFrameEnvelopeWriter.wrap(
                accessUnit,
                streamSerial = 0x0807060504030201L,
                sequence = 0x0A0BL,
                keyFrame = true,
            )

        val expected =
            bytes(
                0x52, 0x50, 0x58, 0x46, // "RPXF"
                0x01, 0x01, 0x01, 0x00, // version, codec H.264, keyframe flag, reserved
                0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, // streamSerial LE
                0x0B, 0x0A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, // sequence LE
                0x05, 0x00, 0x00, 0x00, // payloadLength LE
                0x00, 0x00, 0x00, 0x01, 0x65,
            )
        assertArrayEquals(expected, frame)
    }

    @Test
    fun deltaFrame_clearsKeyframeFlag() {
        val frame = PhoneFrameEnvelopeWriter.wrap(byteArrayOf(1), streamSerial = 1, sequence = 2, keyFrame = false)

        assertEquals(0, frame[6].toInt())
    }

    @Test
    fun payloadLength_isLittleEndian() {
        val accessUnit = ByteArray(300) { (it % 251).toByte() }

        val frame = PhoneFrameEnvelopeWriter.wrap(accessUnit, streamSerial = 1, sequence = 1, keyFrame = false)

        assertEquals(PhoneFrameEnvelopeWriter.HEADER_SIZE + 300, frame.size)
        assertArrayEquals(bytes(0x2C, 0x01, 0x00, 0x00), frame.copyOfRange(24, 28))
        assertArrayEquals(accessUnit, frame.copyOfRange(PhoneFrameEnvelopeWriter.HEADER_SIZE, frame.size))
    }

    private fun bytes(vararg values: Int): ByteArray = ByteArray(values.size) { values[it].toByte() }
}
