package io.github.rcsimbridge

import java.nio.ByteBuffer
import java.nio.ByteOrder

/** UDP packets between PC and phone. Format: protocol/PROTOCOL.md section 2 (the source of truth). */
object UdpProtocol {
    const val PORT = 47100
    const val SERVICE_TYPE = "_rcsimbridge._udp"
    const val VERSION = 1
    const val HEADER = 16

    const val CONTROL = 1
    const val CONFIG = 2
    const val PING = 3
    const val PONG = 4
    const val STATUS = 5
    const val IMU = 6

    const val VIDEO_PORT = 47101
    const val VIDEO_REQUEST = 7
    const val VIDEO_STATUS = 8
    const val VIDEO = 9
    const val VIDEO_DATA = 1164 // data bytes in every fragment but the last

    class Header(val type: Int, val seq: Int, val timestampUs: Long)

    /** fullRange skips max_throttle_pct. Only the app's ESC pulse slider sets it, never a network packet. */
    data class Control(val steer: Int, val throttle: Int, val brake: Int, val fullRange: Boolean = false)

    class Config(val id: Long, val json: String)

    data class Status(
        val phoneState: Int,
        val usb: Boolean,
        val esp32State: Int,
        val esp32ConfigOk: Boolean,
        val configId: Long,
        val controlRx: Int,
        val controlLost: Int,
        val controlOld: Int,
        val steerUs: Int,
        val escUs: Int,
        val usbRttUs: Int,
        val maxGapMs: Int,
        val configRejected: Boolean,
        val latched: Boolean,
    )

    private fun le(b: ByteArray, len: Int) = ByteBuffer.wrap(b, 0, len).order(ByteOrder.LITTLE_ENDIAN)

    /** Header of a valid packet, or null (wrong magic or version, too short). */
    fun header(b: ByteArray, len: Int): Header? {
        if (len < HEADER || b[0] != 'R'.code.toByte() || b[1] != 'B'.code.toByte() || b[2].toInt() != VERSION) return null
        val bb = le(b, len)
        return Header(b[3].toInt() and 0xFF, bb.getInt(4), bb.getLong(8))
    }

    /** CONTROL payload, or null if too short or out of range. */
    fun control(b: ByteArray, len: Int): Control? {
        if (len < HEADER + 8) return null
        val bb = le(b, len)
        val steer = bb.getShort(16).toInt()
        val throttle = bb.getShort(18).toInt() and 0xFFFF
        val brake = bb.getShort(20).toInt() and 0xFFFF
        val flags = bb.getShort(22).toInt() and 0xFFFF
        if (steer !in -1000..1000 || throttle !in 0..1000 || brake !in 0..1000 || flags != 0) return null
        return Control(steer, throttle, brake)
    }

    /** CONFIG payload, or null if too short or id 0. */
    fun config(b: ByteArray, len: Int): Config? {
        if (len < HEADER + 4) return null
        val id = le(b, len).getInt(16).toLong() and 0xFFFFFFFFL
        if (id == 0L) return null
        return Config(id, String(b, HEADER + 4, len - HEADER - 4, Charsets.UTF_8))
    }

    /** True if the VIDEO_REQUEST asks for a key frame, null if too short. */
    fun videoRequest(b: ByteArray, len: Int): Boolean? = if (len < HEADER + 4) null else b[16].toInt() and 1 != 0

    private fun packet(type: Int, seq: Int, timestampUs: Long, payload: Int): ByteBuffer =
        ByteBuffer.allocate(HEADER + payload).order(ByteOrder.LITTLE_ENDIAN)
            .put('R'.code.toByte()).put('B'.code.toByte()).put(VERSION.toByte()).put(type.toByte())
            .putInt(seq).putLong(timestampUs)

    fun pong(seq: Int, timestampUs: Long, pingSeq: Int, pingTimestampUs: Long): ByteArray =
        packet(PONG, seq, timestampUs, 12).putInt(pingSeq).putLong(pingTimestampUs).array()

    fun status(seq: Int, timestampUs: Long, s: Status): ByteArray =
        packet(STATUS, seq, timestampUs, 32)
            .put(s.phoneState.toByte())
            .put((if (s.usb) 1 else 0).toByte())
            .put(s.esp32State.toByte())
            .put((if (s.esp32ConfigOk) 1 else 0).toByte())
            .putInt(s.configId.toInt())
            .putInt(s.controlRx)
            .putInt(s.controlLost)
            .putInt(s.controlOld)
            .putShort(s.steerUs.toShort())
            .putShort(s.escUs.toShort())
            .putInt(s.usbRttUs)
            .putShort(s.maxGapMs.coerceAtMost(65535).toShort())
            .put(((if (s.configRejected) 1 else 0) or (if (s.latched) 2 else 0)).toByte())
            .put(0.toByte())
            .array()

    fun imu(seq: Int, timestampUs: Long, s: ImuSample): ByteArray {
        val b = packet(IMU, seq, timestampUs, 52).putLong(s.sampleUs)
        for (v in s.accel) b.putFloat(v)
        for (v in s.gyro) b.putFloat(v)
        for (v in s.quat) b.putFloat(v)
        return b.putInt(s.flags).array()
    }

    fun videoStatus(seq: Int, timestampUs: Long, requestUs: Long, state: Int, thermal: Int, c: VideoConfig, frames: Int, encodeUs: Int): ByteArray =
        packet(VIDEO_STATUS, seq, timestampUs, 24)
            .putLong(requestUs)
            .put(state.toByte())
            .put(thermal.toByte())
            .putShort(c.width.toShort())
            .putShort(c.height.toShort())
            .putShort(c.fps.toShort())
            .putInt(frames)
            .putInt(encodeUs)
            .array()

    fun videoFragments(size: Int): Int = (size + VIDEO_DATA - 1) / VIDEO_DATA

    /** Fragment [index] of the encoded [frame]. */
    fun video(seq: Int, timestampUs: Long, frameId: Int, index: Int, captureUs: Long, key: Boolean, frame: ByteArray): ByteArray {
        val offset = index * VIDEO_DATA
        val n = minOf(VIDEO_DATA, frame.size - offset)
        return packet(VIDEO, seq, timestampUs, 20 + n)
            .putInt(frameId)
            .putShort(index.toShort())
            .putShort(videoFragments(frame.size).toShort())
            .putLong(captureUs)
            .putInt(if (key) 1 else 0)
            .put(frame, offset, n)
            .array()
    }
}
