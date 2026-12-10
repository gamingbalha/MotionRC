package io.github.rcsimbridge

/** USB line protocol to the ESP32. Format: protocol/PROTOCOL.md (the source of truth). */
object LineProtocol {
    const val VERSION = 1
    val STATE_NAMES = listOf("IDLE", "ARMING", "LOCKED", "ACTIVE", "FAILSAFE")
    const val STATE_FAILSAFE = 4

    private const val HEX = "0123456789ABCDEF"

    fun checksum(body: String): Int {
        var cs = 0
        for (c in body) cs = cs xor c.code
        return cs and 0xFF
    }

    fun frame(body: String): String {
        val cs = checksum(body)
        return "$body*${HEX[cs shr 4]}${HEX[cs and 0x0F]}\n"
    }

    fun command(steer: Int, throttle: Int, brake: Int) = frame("C,$steer,$throttle,$brake,0")
    fun ping(id: Int) = frame("P,$id")
    fun version() = frame("V")

    /** Fields of a received line, type letter first. Null if the checksum does not match. */
    fun parse(line: String): List<String>? {
        val l = line.trimEnd('\r')
        val star = l.lastIndexOf('*')
        if (star < 1 || star != l.length - 3) return null
        val cs = l.substring(star + 1).toIntOrNull(16) ?: return null
        val body = l.substring(0, star)
        if (checksum(body) != cs) return null
        return body.split(',')
    }
}

/** Calibration of one output channel, in microseconds. */
data class ChannelCal(val minUs: Int, val centerUs: Int, val maxUs: Int, val reverse: Boolean) {
    fun fields() = listOf(minUs, centerUs, maxUs, if (reverse) 1 else 0)
}

/** The part of a car profile the ESP32 needs. The firmware validates every value. */
data class FirmwareConfig(
    val hz: Int,
    val armMs: Int,
    val watchdogMs: Int,
    val steering: ChannelCal,
    val throttle: ChannelCal,
    val escMode: Int,
    val maxThrottlePct: Int,
) {
    private val values = listOf(hz, armMs, watchdogMs) + steering.fields() + throttle.fields() + listOf(escMode, maxThrottlePct)

    /** 1..65535, changes when any value changes. The ESP32 reports it back as cfg_id. */
    val id: Int = (values.joinToString(",").hashCode() and 0xFFFF).let { if (it == 0) 1 else it }

    fun line() = LineProtocol.frame("K,$id," + values.joinToString(","))
}
