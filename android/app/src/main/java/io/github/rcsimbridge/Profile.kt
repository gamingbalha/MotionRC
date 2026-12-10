package io.github.rcsimbridge

import org.json.JSONObject

/** A car profile. Fields: profiles/README.md. */
data class Profile(
    val name: String,
    val baud: Int,
    val controlRateHz: Int,
    val netTimeoutMs: Int,
    val firmware: FirmwareConfig,
) {
    companion object {
        fun parse(json: String): Profile {
            val o = JSONObject(json)
            val esc = o.getJSONObject("esc")
            val escMode = when (val mode = esc.getString("mode")) {
                "forward_brake" -> 0
                else -> throw IllegalArgumentException("esc.mode \"$mode\" is not supported yet")
            }
            return Profile(
                name = o.getString("name"),
                baud = o.getJSONObject("usb").getInt("baud"),
                controlRateHz = o.getInt("control_rate_hz").coerceIn(1, 500),
                netTimeoutMs = o.getInt("phone_net_timeout_ms").coerceIn(50, 5000),
                firmware = FirmwareConfig(
                    hz = o.getInt("servo_hz"),
                    armMs = o.getInt("esc_arm_ms"),
                    watchdogMs = o.getInt("esp32_watchdog_ms"),
                    steering = channel(o.getJSONObject("steering")),
                    throttle = channel(o.getJSONObject("throttle")),
                    escMode = escMode,
                    maxThrottlePct = esc.getInt("max_throttle_pct"),
                ),
            )
        }

        private fun channel(o: JSONObject) =
            ChannelCal(o.getInt("min_us"), o.getInt("center_us"), o.getInt("max_us"), o.getBoolean("reverse"))
    }
}
