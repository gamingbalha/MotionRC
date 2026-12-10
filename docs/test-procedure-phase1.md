# Phase 1 test procedure: USB link and failsafes

Goal: prove that **throttle never stays at the last value when a link dies**, and measure the USB latency.

The phone network watchdog (second independent failsafe) arrives in Phase 2 with the UDP link. Phase 1 tests the ESP32 watchdog and the app's own safety behavior.

## Setup

- **Car on a stand, wheels off the ground.** Every test below spins the wheels.
- ESC programmed to forward / brake, battery connected, ESP32 wired as in `wiring.md`.
- Firmware flashed (`pio run -e esp32dev -t upload` or `-e esp32s3`).
- App installed, profile `default.json` unchanged (max throttle 30 %, watchdog 250 ms).
- **Profile changes (since Phase 2):** the phone uses the last profile the PC pushed and keeps it across app updates. Editing `profiles/*.json` and reinstalling the app changes nothing. After any profile change (for example servo end points in T4), push it with `rig run --profile <file>` (see `rig/README.md`), or clear the app's storage (Android Settings > Apps > RC Sim Bridge > Storage > Clear storage) to fall back to the bundled default.
- ESP32 powered by the car through a 5 V UBEC, phone 5 V blocked (see "Power" in `wiring.md`).

## T0: power wiring check (do this first)

1. Measure the UBEC output with a multimeter before connecting it: **4.8 to 5.5 V**.
2. Car battery connected, phone not connected: the ESP32's power LED is on.
3. Connect the phone through the USB power blocker. The app must find the board (T2). If it says "No USB serial device found", your board's USB chip may need 5 V from the USB side: note the board model and report it.
4. Disconnect the car battery, phone still plugged in: **the ESP32's power LED must go out.** If it stays on, the phone still powers the ESP32 and the blocker is not blocking. Stop and fix that before going on.

## T1: logic unit tests (PC, no hardware)

```
cd firmware
pio test -e native
```

Expected: 6 test cases pass. They cover the parser, the pulse mapping, arming, the throttle latch and the watchdog (still active at 249 ms, failsafe at 250 ms). Needs `gcc`/`g++` on the PC (on Windows: MSYS2 / MinGW).

## T2: connect without resetting the board (DTR / RTS)

1. Plug the ESP32 into the phone. Android asks to open RC Sim Bridge: allow it (tick "always" if offered).
2. Check: "Firmware 0.1.0 on esp32 ..." appears, then the state goes `ARMING` (2 s) then `ACTIVE`, "config OK".
3. Press **Disconnect**, wait 10 s, press **Connect**.

Expected: "uptime at hello" keeps growing (for example 25 s, then 37 s). **Fail:** it restarts near 0 s on every connect. Then opening the port resets the board: note the board and USB chip and report it.

## T3: arming

1. Disconnect and reconnect the car battery, or press the ESP32's EN / RST button.

Expected: state `ARMING` for about 2 s, the ESC beeps or blinks its "armed" signal, then `ACTIVE`. The wheels do not move.

## T4: manual drive and throttle limit

1. Turn on **Manual test sliders**.
2. Steering slider full left / right: the servo moves to both ends without buzzing against its end stop. If it buzzes, reduce `min_us` / `max_us` in the profile.
3. Throttle slider to 1000: ESC shows **1650 µs** (30 % of 1500..2000). The wheels spin slowly.
4. Brake slider up while throttle is up: ESC goes **below 1500 µs** (brake wins).
5. Press **Neutral**.

## T5: ESP32 watchdog, measured (commands paused, USB stays connected)

1. Sliders on, throttle slider to about 500. Wheels spin.
2. Turn on **Pause commands**.

Expected: wheels stop, state `FAILSAFE`, steering and ESC both 1500 µs. The app shows "FAILSAFE seen X ms after pausing". **X must be about 250 to 360 ms** (250 ms watchdog + up to 100 ms status interval + USB latency).

3. Turn **Pause commands** off with the throttle slider still at 500.

Expected: state `LOCKED`, **wheels stay stopped** (throttle latch). Move the throttle slider to 0: state `ACTIVE`. Throttle works again.

## T6: USB unplugged while driving

1. Sliders on, throttle about 500, wheels spin.
2. Pull the USB cable at the phone.

Expected: **the motor stops within about 250 ms** (ESP32 watchdog). The ESP32 stays on, since it runs from the car.

3. Plug the cable back in with the throttle slider still at 500.

Expected: the app reconnects. The "uptime at hello" keeps growing (the ESP32 did not reboot) and the config is still OK. State `LOCKED`: **the wheels stay stopped** until the throttle slider goes to 0.

Tip for timing: film the wheel and the phone screen with slow-motion video (240 fps = about 4 ms per frame).

## T7: app killed while driving

1. Sliders on, throttle about 500, wheels spin.
2. Kill the app hard: Android Settings > Apps > RC Sim Bridge > **Force stop**, or from a PC: `adb shell am force-stop io.github.rcsimbridge`.

Expected: wheels stop within about 250 ms (ESP32 watchdog, USB still plugged in). Force stop kills the process without any cleanup, so this tests the ESP32 alone.

3. Open the app again (Connect if needed).

Expected: `LOCKED` or `ACTIVE` with neutral. Sliders are off after a restart, the wheels do not move.

## T8: app sent to the background

1. Sliders on, throttle about 500.
2. Press the Home button (or turn the screen off).

Expected: wheels stop at once. The app switches the sliders off when it is no longer visible and sends neutral.

## T9: ESP32 reset while driving

1. Sliders on, throttle about 500.
2. Press the ESP32's EN / RST button.

Expected: wheels stop (no pulses while it reboots). The app sees config id 0 and sends the config again: `ARMING`, then `LOCKED` until the throttle slider goes to 0.

## T10: invalid config is rejected

1. In `profiles/default.json` set `"servo_hz": 500`, rebuild and install the app, connect. Since Phase 2: push the changed profile instead (see "Profile changes" in Setup).

Expected: "ESP32 rejected the config, error 3", state `IDLE`, no pulses (servo idle, ESC not armed). Restore the value afterwards.

## T11: USB latency and link health

With sliders at rest for about a minute, note:

- USB RTT last / min / avg / max
- Commands sent per second (expected about 100)
- Status received per second (expected about 10)
- ESP32 rx err (expected: stays constant after connecting)

## Results

| Test | Date | Board / USB chip | Phone / Android | ESP32 supply (UBEC / ESC BEC, volts) | Result | Notes (times, RTT) |
|---|---|---|---|---|---|---|
| T0 | | | | | | |
| T1 | | | | | | |
| T2 | | | | | | |
| T3 | | | | | | |
| T4 | | | | | | |
| T5 | | | | | | |
| T6 | | | | | | |
| T7 | | | | | | |
| T8 | | | | | | |
| T9 | | | | | | |
| T10 | | | | | | |
| T11 | | | | | | |
