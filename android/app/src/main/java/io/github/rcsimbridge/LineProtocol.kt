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

    /** ESC pulse the ESP32 outputs for these values. Mirrors escInput and mapChannel in rc_core.cpp. */
    fun escUs(thr: Int, brk: Int): Int {
        var f = if (brk > 0) -brk else thr * maxThrottlePct / 100
        if (throttle.reverse) f = -f
        val c = throttle.centerUs
        return if (f >= 0) c + f * (throttle.maxUs - c) / 1000 else c + f * (c - throttle.minUs) / 1000
    }

    /** Pulses reachable with this profile, max_throttle_pct included. */
    val escUsRange: IntRange get() = escUs(1000, 0).let { a -> escUs(0, 1000).let { b -> minOf(a, b)..maxOf(a, b) } }

    /** Throttle and brake values that make the ESP32 output [us] (inverse of [escUs]). */
    fun commandForEscUs(us: Int): Pair<Int, Int> {
        val c = throttle.centerUs
        // Round up: the firmware's integer division rounds down, so this lands exactly on us.
        val mag = if (us >= c) ceilDiv((us - c) * 1000, throttle.maxUs - c) else -ceilDiv((c - us) * 1000, c - throttle.minUs)
        val f = if (throttle.reverse) -mag else mag
        return when {
            f > 0 && maxThrottlePct > 0 -> Pair(minOf(1000, ceilDiv(f * 100, maxThrottlePct)), 0)
            f < 0 -> Pair(0, minOf(1000, -f))
            else -> Pair(0, 0)
        }
    }

    private fun ceilDiv(a: Int, b: Int) = (a + b - 1) / b
}
