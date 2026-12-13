# Car profiles

One JSON file per car. The PC is the single source of truth: it pushes the active profile to the phone, the phone forwards the calibration to the ESP32 (`K` line, see `protocol/PROTOCOL.md`).

The rig program loads a profile (`--profile`, default `profiles/default.json`) and pushes it to the phone on connect. The phone stores the last profile it received and uses it after a restart. Before it has ever received one (for manual tests without a PC), it uses its bundled copy of `default.json`.

## Fields (profile_version 1)

| Field | Default | Meaning |
|---|---|---|
| `name` | | Shown in the app. |
| `usb.baud` | 115200 | Must match `USB_BAUD` in `firmware/platformio.ini`. Ignored by native USB (ESP32-S3). |
| `control_rate_hz` | 100 | Control packets per second (PC to phone) and commands per second (phone to ESP32). |
| `phone_net_timeout_ms` | 300 | Phone network watchdog: no control packet for this long, the phone sends neutral. Keep it above the largest normal gap ("max gap" in the app and the rig program). |
| `servo_hz` | 50 | Pulse frequency for servo and ESC. **Keep 50 for analog servos.** Higher rates (for example 333) only for digital servos that are rated for it, or an analog servo can overheat. |
| `esc_arm_ms` | 2000 | Neutral time after the first config before throttle is accepted. |
| `esp32_watchdog_ms` | 250 | No valid command for this long: throttle neutral, steering center. |
| `steering.min_us` / `center_us` / `max_us` | 1000 / 1500 / 2000 | Pulse widths for full left / center / full right. Use `center_us` as steering trim. Reduce min / max if the servo hits the end stops. |
| `steering.reverse` | false | Set to true if the car steers the wrong way. |
| `throttle.min_us` / `center_us` / `max_us` | 1000 / 1500 / 2000 | ESC pulse widths: full brake / neutral / full forward. |
| `throttle.reverse` | false | Set to true if the motor runs backwards on throttle. |
| `esc.mode` | `forward_brake` | Only `forward_brake` exists in v1. Reverse modes come with the shifter feature. |
| `esc.max_throttle_pct` | 30 | Forward throttle limit, enforced in the firmware. Raise it once everything works. |
| `video.width` / `height` | 1280 / 720 | Picture size. The phone uses the closest size its camera offers. The whole `video` section is optional. |
| `video.fps` | 60 | Frames per second, 5 to 120. Falls back to the fastest rate the camera offers. More fps means less delay, but more heat. |
| `video.bitrate_kbps` | 8000 | Data rate, 200 to 50000. Lower it if frames get lost or the control link shows larger gaps. |
| `video.rotate_deg` | 0 | Turns the picture on the PC: 0, 90, 180 or 270. |
| `motion.forward` | `-z` | The side of the phone that points to the front of the car, see below. The whole `motion` section is optional and used by the rig program only. |
| `motion.filter_hz` | 5 | Low-pass filter, 0.5 to 30. Lower = smoother, but a filter adds delay: about 205 / `filter_hz` ms (5 Hz: 41 ms). |
| `motion.delay_ms` | 80 | Time from the real movement to the motion output, 0 to 1000. Set it to your "light to screen" median from `rig video --latency`, so that the rig moves together with the picture. The filter's delay is already part of it. Below the filter's delay it cannot go: lower values then just mean "as fast as possible". |
| `motion.accel_gain` / `max_accel` | 1.0 / 10 | Factor for surge, sway and heave, then the hard limit in m/s². |
| `motion.angle_gain` / `max_angle_deg` | 1.0 / 20 | Factor for pitch, roll and yaw rate, then the hard limit for pitch and roll in degrees. |
| `motion.max_yaw_rate_dps` | 180 | Hard limit for the yaw rate in degrees per second. |
| `motion.simhub` | `127.0.0.1:30777` | Where SimHub listens. Empty (`""`) = no output to SimHub. |

## Phone position (`motion.forward`)

Only the direction matters, no angles: the rig program waits until the car has stood still for a second and takes "up" from gravity. A phone that is tilted up or down is fine.

Phone axes (Android): **x** to the right side, **y** to the top edge, **z** out of the screen, all seen with the phone upright in front of you.

| Phone on the car | `forward` |
|---|---|
| Back camera looks ahead (the normal case, upright or landscape) | `-z` |
| Lies flat, top edge to the front | `y` |
| Lies flat, bottom edge to the front | `-y` |
| Lies flat, left or right side to the front | `-x` or `x` |

The car must stand **on level ground** for this, otherwise that slope counts as level. Press **L** in the `rig run` window to take it again.

## ESCs that only have forward / reverse

`truck.json` is an example, calibrated on a real truck: neutral at 1725 µs, full forward 1250, full reverse 2200 (`throttle.reverse` is on, because this ESC drives forward below neutral). It has `max_throttle_pct` 100 because this truck is geared down and slow. **Start with 30 on any other car.** With such an ESC:

- **The brake pedal drives backwards.** There is no brake, and after a failsafe the car rolls out.
- **`max_throttle_pct` limits only forward.** The brake pedal always goes to the end of the range: `throttle.min_us`, or `max_us` with `throttle.reverse`. Move that value toward neutral to limit reverse.
- **Always start the rig with the right profile.** With another car's profile the resting pulse is not this ESC's neutral, and the motor can run with no pedal pressed.

## Finding your ESC's neutral

Many ESCs do not use exactly 1500 µs as neutral, and some run forward below neutral. Symptom: the motor turns as soon as the ESC is on, or the throttle slider slows the car down.

1. Wheels off the ground. In the app, turn on **Manual test sliders**.
2. Move the **ESC pulse** slider slowly. The bar above it shows where the profile expects forward (green) and brake / reverse (orange).
3. Find the pulse where the motor stops. That is your ESC's neutral: put it in `throttle.center_us`. If the motor runs forward on the orange side, also set `throttle.reverse: true`.
4. Push the profile with `rig run` and check again: the motor must stop at the white line.

**This slider has no throttle limit.** It covers the whole `min_us` to `max_us` range, so its ends are full power. The label says when you are above `max_throttle_pct`. The throttle slider and the rig's pedal stay limited. Pulses on the forward side need firmware 0.2.0 or newer: with older firmware the app shows `FAILSAFE` there and the motor stays at neutral.

## Input mapping (`input.steering`, `input.throttle`, `input.brake`)

Used by the rig program only. Find your device names and axis numbers with `rig axes` (see `rig/README.md`).

| Field | Default | Meaning |
|---|---|---|
| `device` | `""` | Part of the device name, case ignored (for example `"G29"`). Must match exactly one connected controller, otherwise the rig sends neutral. Empty works only with a single controller. Steering and pedals can be different devices. |
| `axis` | 0 / 1 / 2 | Axis number on that device, as shown by `rig axes`. |
| `invert` | false | Steering: swaps left and right. Pedals: swaps released and pressed. Most pedals need `true` if they read "pressed" when at rest. |
| `deadzone` | 0.02 / 0.05 | Fraction of travel that counts as zero: around the center for steering, at the released end for pedals. |
| `curve` | 1.0 | Response curve exponent. 1 = linear, above 1 = finer control near center / near released, below 1 = more sensitive. |

Steering uses the whole axis range: set your wheel's rotation (for example 180 to 360 degrees) in its driver software (Logitech G Hub, Fanatec, ...), or a 900 degree wheel needs 450 degrees of turn for full lock.

**Arming:** after the start and after a controller was unplugged, the rig sends neutral until you have pressed throttle and brake fully together (0.3 to 5 s) and released both. A stuck pedal cannot move the car that way, and a Logitech G29 only knows its pedal positions after they have moved once. "Fully" means 0.8 or more and "released" means 0 on the Input line: raise `deadzone` if a released pedal does not reach 0. The old field `settle_ms` is ignored.

If your pedals share one combined axis (an option in some wheel drivers), switch to separate axes in the driver.
