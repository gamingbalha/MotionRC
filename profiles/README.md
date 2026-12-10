# Car profiles

One JSON file per car. The PC is the single source of truth: it pushes the active profile to the phone, the phone forwards the calibration to the ESP32 (`K` line, see `protocol/PROTOCOL.md`).

**Phase 1 stand-in:** there is no PC program yet, so the Android app bundles this folder and uses `default.json`. To change a value, edit the file and rebuild the app.

## Fields (profile_version 1)

| Field | Default | Meaning |
|---|---|---|
| `name` | | Shown in the app. |
| `usb.baud` | 115200 | Must match `USB_BAUD` in `firmware/platformio.ini`. Ignored by native USB (ESP32-S3). |
| `control_rate_hz` | 100 | Commands per second sent to the ESP32. |
| `servo_hz` | 50 | Pulse frequency for servo and ESC. **Keep 50 for analog servos.** Higher rates (for example 333) only for digital servos that are rated for it, or an analog servo can overheat. |
| `esc_arm_ms` | 2000 | Neutral time after the first config before throttle is accepted. |
| `esp32_watchdog_ms` | 250 | No valid command for this long: throttle neutral, steering center. |
| `steering.min_us` / `center_us` / `max_us` | 1000 / 1500 / 2000 | Pulse widths for full left / center / full right. Use `center_us` as steering trim. Reduce min / max if the servo hits the end stops. |
| `steering.reverse` | false | Set to true if the car steers the wrong way. |
| `throttle.min_us` / `center_us` / `max_us` | 1000 / 1500 / 2000 | ESC pulse widths: full brake / neutral / full forward. |
| `throttle.reverse` | false | Set to true if the motor runs backwards on throttle. |
| `esc.mode` | `forward_brake` | Only `forward_brake` exists in v1. Reverse modes come with the shifter feature. |
| `esc.max_throttle_pct` | 30 | Forward throttle limit, enforced in the firmware. Raise it once everything works. |

Phase 2 adds input mapping (axes, inversion, deadzone, curves) and network values (phone network timeout, IMU rate).
