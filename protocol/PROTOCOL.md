# RC Sim Bridge protocol

Single source of truth for every message format in the project.

| Link | Transport | Status |
|---|---|---|
| Phone to ESP32 | USB serial, text lines | **v1, implemented (Phase 1)** |
| PC to phone, phone to PC | UDP | Phase 2 (not defined yet) |

---

## 1. USB link (phone <-> ESP32), protocol version 1

### 1.1 Framing

Every message is one ASCII line:

```
<TYPE>,<field>,<field>,...*<CS>\n
```

- `TYPE`: one uppercase letter.
- Fields: separated by `,`, no spaces. Phone to ESP32 fields are always decimal integers. ESP32 to phone fields may also be short text (firmware version, board name) without `,` or `*`.
- `CS`: checksum, two hex digits (upper or lower case accepted). It is the **XOR of every byte from `TYPE` up to, not including, `*`** (same scheme as NMEA GPS sentences).
- A line ends with `\n`. A `\r` before it is ignored.
- Maximum line length: 127 bytes. Longer lines are dropped.
- Baud rate: 115200 by default (`USB_BAUD` in `firmware/platformio.ini`, `usb.baud` in the profile). Native USB (ESP32-S3) ignores the baud rate.

A line is **valid** only if the checksum matches, the field count is exact, and every value is in range. Invalid lines are dropped and counted (`rx_err` in the status line). **Only valid command lines feed the ESP32 watchdog.**

Test vectors (use them in tests on both sides):

```
C,0,0,0,0*43
C,-250,400,0,0*6D
V*56
P,42*7A
K,1,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,0,30*79
```

### 1.2 Phone to ESP32

| Line | Meaning |
|---|---|
| `V` | Request the hello line. |
| `K,id,hz,arm_ms,wd_ms,s_min,s_center,s_max,s_rev,t_min,t_center,t_max,t_rev,esc_mode,max_thr_pct` | Configuration (calibration + safety values). |
| `C,steer,throttle,brake,flags` | Drive command. |
| `P,id` | Ping. The ESP32 echoes it back unchanged. |

**`K` fields**

| Field | Range | Meaning |
|---|---|---|
| `id` | 1..65535 | Identifies this config. The ESP32 reports it back (`cfg_id`) so the phone knows its config is active. The phone uses a new id whenever any value changes. Resending an identical config (same id and values) is ignored. |
| `hz` | 40..400 | Servo / ESC pulse frequency. 50 for analog servos. |
| `arm_ms` | 0..10000 | Neutral time after the first config before throttle is accepted (ESC arming). |
| `wd_ms` | 50..2000 | ESP32 watchdog timeout. |
| `s_min`, `s_center`, `s_max` | 500..2500 µs | Steering pulse widths. Must satisfy `min < center < max` and `max < 1000000 / hz`. |
| `s_rev` | 0 or 1 | Reverse steering direction. |
| `t_min`, `t_center`, `t_max`, `t_rev` | as above | Same for the ESC (throttle) channel. |
| `esc_mode` | 0 | `0` = forward/brake. Other values are reserved for the shifter / reverse feature and rejected in v1. |
| `max_thr_pct` | 0..100 | Forward throttle limit, enforced in the firmware. |

**`C` fields**

| Field | Range | Meaning |
|---|---|---|
| `steer` | -1000..1000 | -1000 full left, 0 center, 1000 full right. |
| `throttle` | 0..1000 | Throttle pedal. |
| `brake` | 0..1000 | Brake pedal. **Brake wins**: if `brake > 0`, throttle is ignored. |
| `flags` | 0 | Reserved (gear, reverse request, ...). Must be 0 in v1. |

### 1.3 ESP32 to phone

| Line | When | Meaning |
|---|---|---|
| `H,proto,fw,board,reset_reason,uptime_ms` | At boot and as reply to `V` | `proto` = 1. `fw` = firmware version (text). `board` = `esp32` or `esp32s3`. `reset_reason` = ESP-IDF `esp_reset_reason()` code (1 power on, 3 software, 4 panic, 5/6/7 watchdog, 9 brownout). `uptime_ms` = time since boot. If it is near 0 every time the phone connects, opening the port resets the board (see DTR/RTS in `docs/wiring.md`). |
| `S,state,cfg_id,steer_us,esc_us,rx_ok,rx_err,cmd_age_ms` | 10 times per second | Status. `cfg_id` 0 = no config yet. `steer_us`/`esc_us` = pulses being output right now (0 = no output). `cmd_age_ms` = time since the last valid command, 65535 = none. |
| `P,id` | Reply to `P` | Ping echo. |
| `E,code` | Reply to a rejected `K` | 2 = wrong format, 3 = value out of range, 4 = unsupported value. The previous config stays active. |

The ESP32 never blocks on writing. If the phone is not reading, status lines are dropped.

### 1.4 ESP32 states

| Code | State | Steering output | ESC output |
|---|---|---|---|
| 0 | `IDLE` | none (pin low) | none (pin low) |
| 1 | `ARMING` | follows commands if fresh, else center | neutral |
| 2 | `LOCKED` | follows commands if fresh, else center | neutral |
| 3 | `ACTIVE` | follows commands | follows commands |
| 4 | `FAILSAFE` | center | neutral |

"Fresh" means the last valid command arrived less than `wd_ms` ago.

```
IDLE --first valid K--> ARMING --arm_ms elapsed--> LOCKED
LOCKED --fresh command with throttle 0--> ACTIVE
LOCKED / ACTIVE --no valid command for wd_ms--> FAILSAFE
FAILSAFE --fresh command--> LOCKED
ACTIVE --new K (any value different)--> LOCKED
```

- **No output before the first config.** The ESP32 does not invent calibration values. With no pulses, an ESC does not arm and a servo stays idle.
- **Throttle latch.** After arming, after a failsafe, and after a config change, throttle stays neutral until a command arrives with `throttle = 0`. A link that comes back while the pedal is held cannot make the car jump.
- **Config is kept in RAM only.** After a reset the ESP32 is back in `IDLE` and the phone sends the config again (it watches `cfg_id` in the status line).

### 1.5 Pulse mapping (done on the ESP32)

For a channel with `min`, `center`, `max`, `reverse` and an input `f` in -1000..1000:

```
if reverse: f = -f
pulse = center + f * (max - center) / 1000    when f >= 0
pulse = center + f * (center - min) / 1000    when f < 0
```

- Steering: `f = steer`.
- ESC: `f = -brake` if `brake > 0`, else `f = throttle * max_thr_pct / 100`.

In forward/brake mode, pulses below center are the brake zone. **Program your ESC to forward/brake (no reverse).** If the ESC allows reverse, the brake pedal can engage reverse.

### 1.6 Measuring USB latency

The phone sends `P,id` five times per second and measures the time until the echo arrives (`SystemClock.elapsedRealtimeNanos`). The debug screen shows last / min / avg / max round-trip time. One-way latency is roughly half of it.

### 1.7 Why text and not binary (trade-off)

| | Text lines (chosen) | Binary frames |
|---|---|---|
| Debugging | Readable in any serial monitor | Needs a decoder |
| Size | about 15-60 bytes per line | about 8-20 bytes |
| Time on the wire at 115200 baud | about 1.5-5 ms | about 1-2 ms |
| Framing | `\n` ends a line, resync is automatic | Needs start bytes + length + escaping |
| Integrity | XOR checksum + strict parsing | CRC needed |

At 100 commands per second a command line uses about 15-20 % of a 115200 baud link. The extra 1-3 ms is small next to Wi-Fi latency. If that ever matters, raise the baud rate first (CH34x and CP210x handle 460800 or more). Binary only pays off on a slow or noisy link, which a USB cable is not. The XOR checksum is weak against many bit errors, but USB already protects every packet with a CRC. The checksum mainly catches half lines (for example after a reset in the middle of a line) and the ESP32 boot ROM messages.

---

## 2. UDP link (PC <-> phone)

Defined in Phase 2. Requirements from the project brief, to keep in mind:

- Every packet: protocol version, message type, sequence number, sender timestamp (monotonic).
- Control packet: steering, throttle, brake, flags, plus reserved room for gear and future fields.
- IMU packet: accel xyz, gyro xyz, orientation (if available), timestamp.
- Config packet: PC pushes the active car profile to the phone.
- Ping / pong for round-trip time.
- Transport independent, so a BLE transport (iPhone) can carry the same messages later.
