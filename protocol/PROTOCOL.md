# RC Sim Bridge protocol

Single source of truth for every message format in the project.

| Link | Transport | Status |
|---|---|---|
| Phone to ESP32 | USB serial, text lines | **v1, implemented (Phase 1)** |
| PC to phone, phone to PC | UDP, binary | **v1, implemented (Phase 2)** |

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
| `max_thr_pct` | 0..100 | Forward throttle limit, enforced in the firmware (except for `C` lines with the full range flag). |

**`C` fields**

| Field | Range | Meaning |
|---|---|---|
| `steer` | -1000..1000 | -1000 full left, 0 center, 1000 full right. |
| `throttle` | 0..1000 | Throttle pedal. |
| `brake` | 0..1000 | Brake pedal. **Brake wins**: if `brake > 0`, throttle is ignored. |
| `flags` | 0 or 1 | Bit 0 = full range: `max_thr_pct` is skipped for this command. For bench calibration only (the app's ESC pulse slider); commands from the network always use 0. The throttle latch and the watchdog still apply. Needs firmware 0.2.0, older firmware rejects the line and goes to `FAILSAFE`. Other bits are reserved and must be 0. |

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
- ESC: `f = -brake` if `brake > 0`, else `f = throttle * max_thr_pct / 100` (with the full range flag: `f = throttle`).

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

## 2. UDP link (PC <-> phone), protocol version 1

### 2.1 Transport and discovery

- The phone listens on **UDP port 47100**.
- The phone advertises itself via mDNS / DNS-SD as service type **`_rcsimbridge._udp`** (instance name "RC Sim Bridge <phone model>"). The PC can also be given the phone's IP address by hand.
- The phone answers to the IP address and port the PC sent from. The PC accepts packets on its socket from any source port.
- UDP, not TCP: a lost packet is simply replaced by the next one, nothing waits for it.

### 2.2 Packet layout

Binary, **little-endian**. Every packet starts with a 16 byte header:

| Offset | Size | Field | Meaning |
|---|---|---|---|
| 0 | 2 | magic | `52 42` ("RB") |
| 2 | 1 | version | 1 |
| 3 | 1 | type | see below |
| 4 | 4 | seq | u32, counts packets of this type from this sender, wraps around |
| 8 | 8 | timestamp_us | u64, sender's **monotonic** clock in µs (PC: `Stopwatch`, phone: `elapsedRealtimeNanos`). Not wall clock time. |

Receivers drop packets with a wrong magic, another version, or a payload shorter than defined. **Longer payloads are accepted and the extra bytes ignored**: that is the room for new fields within version 1. Sequence numbers are compared as a signed 32 bit difference, so wrap-around works.

| Type | Name | Direction | Rate |
|---|---|---|---|
| 1 | CONTROL | PC to phone | `control_rate_hz` (100) |
| 2 | CONFIG | PC to phone | until the phone reports it active |
| 3 | PING | PC to phone | 5 per second |
| 4 | PONG | phone to PC | reply to each PING |
| 5 | STATUS | phone to PC | 10 per second |
| 6 | IMU | phone to PC | 100 per second while the phone is in state 1 (driving) |
| 7 | VIDEO_REQUEST | PC to phone, port 47101 | 5 per second, plus one at once after a loss |
| 8 | VIDEO_STATUS | phone to PC, from port 47101 | reply to each VIDEO_REQUEST |
| 9 | VIDEO | phone to PC, from port 47101 | several per video frame |

**CONTROL** (payload 8 bytes, same meaning as the USB `C` line)

| Offset | Type | Field |
|---|---|---|
| 16 | i16 | steer, -1000..1000 |
| 18 | u16 | throttle, 0..1000 |
| 20 | u16 | brake, 0..1000 |
| 22 | u16 | flags, reserved, must be 0 (gear, reverse request, ...) |

Out-of-range values: the phone drops the packet.

**CONFIG**

| Offset | Type | Field |
|---|---|---|
| 16 | u32 | config_id, not 0. The PC picks a new one for every profile it sends. |
| 20 | bytes | the car profile as UTF-8 JSON (format: `profiles/README.md`), to the end of the packet |

Keep the whole packet under 1200 bytes (minified JSON) so it fits in one Wi-Fi frame without IP fragmentation. The phone checks the profile, stores it (it keeps the last received profile across restarts) and reports `config_id` in STATUS. The PC resends every 500 ms until STATUS shows its id. The USB baud rate from a new profile only applies at the next USB connect.

**PING**: no payload. **PONG** (payload 12 bytes):

| Offset | Type | Field |
|---|---|---|
| 16 | u32 | seq of the PING |
| 20 | u64 | timestamp_us of the PING (echoed) |

Round-trip time = PC clock now - echoed timestamp. The PONG header carries the phone's clock, so the PC can also estimate the clock offset between the two (needed for video / motion sync in later phases): `offset = phone_ts - (ping_ts + rtt / 2)`.

**STATUS** (payload 32 bytes), sent to the session owner only

| Offset | Type | Field |
|---|---|---|
| 16 | u8 | phone_state: 0 no controller, 1 driving, 2 network timeout (neutral), 3 manual test mode |
| 17 | u8 | usb: 0 disconnected, 1 connected |
| 18 | u8 | esp32_state: 0..4 as in 1.4, 255 unknown |
| 19 | u8 | esp32_config_ok: 1 = the ESP32 runs the phone's calibration |
| 20 | u32 | config_id of the active profile from the PC, 0 = none yet |
| 24 | u32 | control_rx: CONTROL packets accepted from the current controller |
| 28 | u32 | control_lost: sequence numbers that never arrived (current controller) |
| 32 | u32 | control_old: late or duplicate CONTROL packets dropped (current controller) |
| 36 | u16 | steer_us: steering pulse the ESP32 outputs |
| 38 | u16 | esc_us: ESC pulse the ESP32 outputs |
| 40 | u32 | usb_rtt_us: average phone <-> ESP32 round-trip time |
| 44 | u16 | max_gap_ms: largest gap between accepted CONTROL packets in the last full second |
| 46 | u8 | flags: bit 0 = the last CONFIG was rejected, bit 1 = throttle latched |
| 47 | u8 | reserved |

**IMU** (payload 52 bytes), sent to the session owner only

| Offset | Type | Field |
|---|---|---|
| 16 | u64 | sample_us: when the sensor measured, same clock as the header timestamp |
| 24 | 3 x f32 | acceleration x, y, z in m/s², **with gravity** (at rest: +9.81 along the axis that points up) |
| 36 | 3 x f32 | rotation rate x, y, z in rad/s, right-handed |
| 48 | 4 x f32 | orientation as a quaternion x, y, z, w, rotates phone axes into a world with z up. Its compass direction is arbitrary (Android `TYPE_GAME_ROTATION_VECTOR`). Sent for diagnosis, the rig program does not use it. |
| 64 | u8 | flags: bit 0 = rotation rate valid, bit 1 = orientation valid |
| 65 | 3 bytes | reserved, 0 |

Axes are the phone's own (Android sensor axes: x right, y to the top edge, z out of the screen, phone upright). The phone reads its sensors at 200 Hz and **averages** them down to 100 Hz: skipping every second value would turn motor vibration into a false slow movement. Gravity, car axes, filter, limits and delay are the PC's job.

### 2.3 Session and safety rules (phone)

- **Owner:** the address that sent the last accepted CONFIG. CONTROL from any other address is ignored. A CONFIG from a new address takes over. CONTROL before any CONFIG is ignored.
- **Order:** a CONTROL packet is accepted only if its seq is newer than the last accepted one. A new CONFIG resets this.
- **Network watchdog:** no accepted CONTROL for `phone_net_timeout_ms` (profile, default 300 ms): the phone sends neutral to the ESP32 and reports state 2. The phone decides this alone.
- **Throttle latch (phone):** throttle is forwarded as 0 until a CONTROL packet arrives with throttle 0. It latches at start, after every network timeout and when manual test mode ends. Steering and brake pass through. This is the same rule as the ESP32 latch, one level up: when the network comes back with the pedal held, the car does not jump.
- **USB keepalive:** the phone forwards each CONTROL to the ESP32 at once and repeats the last values on its own `control_rate_hz` timer. So the ESP32 watchdog (250 ms) only watches the phone and the USB cable, and the network watchdog (300 ms) only watches the network. Two independent failsafes.
- **PING** is answered for any sender.

### 2.4 Why binary here and text on USB

UDP already delivers whole packets with a checksum, so the framing and checksum that make the text format useful on USB are not needed. Fixed binary fields need no parsing and leave room for IMU data (Phase 4) at high rates. Wi-Fi bandwidth is not a concern either way.

### 2.5 Test vectors (hex)

Used byte for byte by the C# and Kotlin tests.

```
CONTROL seq 1, t 1000, steer -250, throttle 400, brake 0, flags 0
52 42 01 01 01 00 00 00 E8 03 00 00 00 00 00 00 06 FF 90 01 00 00 00 00

CONFIG seq 1, t 0, config_id 0x01020304, JSON "{}"
52 42 01 02 01 00 00 00 00 00 00 00 00 00 00 00 04 03 02 01 7B 7D

PING seq 7, t 123456789
52 42 01 03 07 00 00 00 15 CD 5B 07 00 00 00 00

PONG seq 3, t 5000000, ping seq 7, ping t 123456789
52 42 01 04 03 00 00 00 40 4B 4C 00 00 00 00 00 07 00 00 00 15 CD 5B 07 00 00 00 00

STATUS seq 5, t 2000, state 1, usb 1, esp32 3, config ok 1, config_id 0xDEADBEEF,
rx 100, lost 2, old 1, steer 1500, esc 1650, usb rtt 1234, max gap 25, flags 0
52 42 01 05 05 00 00 00 D0 07 00 00 00 00 00 00 01 01 03 01 EF BE AD DE 64 00 00 00
02 00 00 00 01 00 00 00 DC 05 72 06 D2 04 00 00 19 00 00 00

IMU seq 4, t 5000000, sample t 4990000, accel 1 -2 9.5, gyro 0.5 -0.25 0, orientation 0 0 0 1, both valid
52 42 01 06 04 00 00 00 40 4B 4C 00 00 00 00 00 30 24 4C 00 00 00 00 00 00 00 80 3F 00 00 00 C0 00 00 18 41
00 00 00 3F 00 00 80 BE 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 80 3F 03 00 00 00
```

## 3. Video link (phone -> PC)

Video has its own socket on the phone (**UDP port 47101**), its own threads and its own program on the PC (`rig video`). It shares nothing with the control link except the packet header of 2.2, so a video problem cannot hold up a control packet.

### 3.1 Session

- The PC sends VIDEO_REQUEST five times per second for as long as it wants video. The phone answers each with VIDEO_STATUS and sends VIDEO to the address the request came from.
- No request for 2 seconds: the phone stops the camera and the encoder (heat, battery).
- The phone streams only if **video is switched on in the app** and the request comes from the **IP address of the current controller** (2.3). It never streams to anyone else. There is no encryption or password yet (planned with the pairing in Phase 6), so use a network you trust.

### 3.2 Packets

**VIDEO_REQUEST** (payload 4 bytes)

| Offset | Type | Field |
|---|---|---|
| 16 | u8 | flags: bit 0 = send a key frame now |
| 17 | 3 bytes | reserved, 0 |

**VIDEO_STATUS** (payload 24 bytes)

| Offset | Type | Field |
|---|---|---|
| 16 | u64 | timestamp_us of the request (echoed). With the header timestamp this gives the round-trip time and the clock offset, as in PONG. |
| 24 | u8 | state: 0 switched off in the app, 1 the PC is not the controller, 2 starting, 3 streaming, 4 camera or encoder error |
| 25 | u8 | thermal: Android thermal status 0 (none) to 6 (shutdown), 255 = unknown |
| 26 | u16 | width |
| 28 | u16 | height |
| 30 | u16 | fps the camera was set to (can be lower than the profile asks for) |
| 32 | u32 | frames encoded since the stream started |
| 36 | u32 | encode_us: average time from capture to the encoded frame |

**VIDEO** (payload 20 bytes + data). One encoded frame, split into fragments:

| Offset | Type | Field |
|---|---|---|
| 16 | u32 | frame_id, +1 per frame |
| 20 | u16 | fragment index, from 0 |
| 22 | u16 | fragment count of this frame |
| 24 | u64 | capture_us: when the camera captured the frame, same clock as the header timestamp |
| 32 | u8 | flags: bit 0 = key frame |
| 33 | 3 bytes | reserved, 0 |
| 36 | bytes | H.264 data |

- Every fragment except the last carries exactly **1164 data bytes**, so a packet is at most 1200 bytes.
- The data is an H.264 byte stream (start codes, "Annex B"). Every key frame starts with SPS and PPS, so a decoder can start at any key frame.

### 3.3 Loss

A frame is dropped if any fragment is missing when a newer frame starts. The following frames refer to the missing one, so the PC shows the last good picture, sets the key frame flag in its requests and continues at the next key frame. Nothing is sent twice and nothing waits in a queue: an old picture is worthless for driving.

### 3.4 Test vectors (hex)

```
VIDEO_REQUEST seq 2, t 1000, key frame wanted
52 42 01 07 02 00 00 00 E8 03 00 00 00 00 00 00 01 00 00 00

VIDEO_STATUS seq 3, t 5000000, request t 1000, state 3, thermal 1, 1280x720, 60 fps, 600 frames, encode 9000 us
52 42 01 08 03 00 00 00 40 4B 4C 00 00 00 00 00 E8 03 00 00 00 00 00 00 03 01 00 05 D0 02 3C 00 58 02 00 00 28 23 00 00

VIDEO seq 9, t 5000000, frame 258, fragment 1 of 2, capture t 4990000, key frame, data AA BB
52 42 01 09 09 00 00 00 40 4B 4C 00 00 00 00 00 02 01 00 00 01 00 02 00 30 24 4C 00 00 00 00 00 01 00 00 00 AA BB
```
