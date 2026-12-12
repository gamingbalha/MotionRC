# Phase 1 test procedure: USB link and failsafes

Goal: prove that **throttle never stays at the last value when a link dies**, and measure the USB latency.

The phone network watchdog (second independent failsafe) arrives in Phase 2 with the UDP link. Phase 1 tests the ESP32 watchdog, the app's own safety behavior and, with phone power (option A), the ESC's own signal-loss behavior.

## Setup

- **Car on a stand, wheels off the ground.** Every test below spins the wheels.
- ESC programmed to forward / brake, battery connected, ESP32 wired as in `wiring.md`.
- **Power option:** A (phone powers the ESP32) or B (car powers the ESP32 through a 5 V UBEC, phone 5 V blocked). See "Power" in `wiring.md`. Where the expected results differ, the test says so.
- Firmware flashed with the ESP32 plugged into the PC: `pio run -e esp32dev -t upload` (or `-e esp32s3`).
- App installed. Most phones have one USB-C port, so install the app first (USB debugging, `./gradlew installDebug` or Android Studio), then unplug the PC cable and plug in the OTG adapter. If you need `adb` while the ESP32 is plugged in, use Wireless debugging (Developer options, Android 11 and newer).
- Phone charged. With option A it powers the ESP32 and cannot charge through a plain OTG adapter.
- Profile `default.json` unchanged (max throttle 30 %, watchdog 250 ms).
- **Profile changes (since Phase 2):** the phone uses the last profile the PC pushed and keeps it across app updates. Editing `profiles/*.json` and reinstalling the app changes nothing. After any profile change (for example servo end points in T4), push it with `rig run --profile <file>` (see `rig/README.md`), or clear the app's storage (Android Settings > Apps > RC Sim Bridge > Storage > Clear storage) to fall back to the bundled default.

### More than one car

The ESP32 and the phone move between cars, so:

- **One profile per car.** Copy `profiles/default.json` to for example `profiles/car-1.json` and `profiles/car-2.json` and set `"name"`. Only change values a car really needs (end points, `reverse`). After moving the electronics to the other car, push that car's profile before driving.
- **Run the whole procedure on the first car.** On every other car, repeat the tests that depend on the car's ESC, servo and wiring: **T0, T3, T4, T6.** T6 is a gate per car (see there).

### Samsung phones

- If installing the app over USB fails, check Settings > Security and privacy > **Auto Blocker**. Per [Samsung's support page](https://www.samsung.com/us/support/answer/ANS10003636/) it blocks apps from unauthorized sources and commands sent over a USB cable, and it is on by default on some newer phones. Turn it off while you develop. (Not tested with this app.)

## T0: power wiring check (do this first, and again after every rewiring)

**Option A (phone power):**

1. Before connecting anything, check the wiring: the ESC's red wire goes to the servo's red wire only. **Nothing** is connected to the ESP32's 5V, VIN or 3V3 pins. With a multimeter on continuity: the ESP32's GND and the ESC's black / brown wire beep.
2. Car battery connected, phone **not** connected: **the ESP32's power LED must stay off, not even dim.** If it lights up, power from the car reaches the ESP32 (a red wire, or a signal wire feeding it). Stop and fix that before going on.
3. Car battery disconnected, connect the phone (OTG adapter + data cable): the ESP32's power LED is on. The app must find the board (T2). If the LED is on but the app says "No USB serial device found", try another cable (many cables only carry power).

**Option B (car power):**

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

Already run during development (see the results table). Run it again only after changing firmware code.

## T2: connect without resetting the board (DTR / RTS)

1. Plug the ESP32 into the phone. Android asks to open RC Sim Bridge: allow it (tick "always" if offered).
2. Check: "Firmware 0.2.0 on esp32 ..." appears, then the state goes `ARMING` (2 s) then `ACTIVE`, "config OK".
3. Press **Disconnect**, wait 10 s, press **Connect**.

Expected: "uptime at hello" keeps growing (for example 25 s, then 37 s). **Fail:** it restarts near 0 s on every connect. Then opening the port resets the board: note the board and USB chip and report it.

## T3: arming

1. Press the ESP32's EN / RST button.

Expected: state `ARMING` for about 2 s, the ESC beeps or blinks its "armed" signal, then `ACTIVE`. The wheels do not move.

2. **Option A:** unplug and replug the USB cable (this switches the ESP32 off and on). Expected: the same as step 1, and "Last reset: power on / EN pin".
   **Option B:** disconnect and reconnect the car battery. Expected: the same as step 1.
3. **Option A only:** with the app `ACTIVE`, disconnect the car battery, then connect it again. Expected: the ESC beeps its arming tones by itself (the ESP32 was already sending neutral), the wheels do not move, the app stays `ACTIVE`.

## T4: manual drive and throttle limit

1. Turn on **Manual test sliders**.
2. Steering slider full left / right: the servo moves to both ends without buzzing against its end stop. If it buzzes, reduce `min_us` / `max_us` in the profile.
3. Throttle slider to 1000: ESC shows **1650 µs** (30 % of 1500..2000). The wheels spin slowly.
4. Brake slider up while throttle is up: ESC goes **below 1500 µs** (brake wins).
5. Press **Neutral**. The **ESC pulse** slider has no throttle limit (it goes to the profile's `max_us`, full power), so leave it alone here. It is for finding an ESC's neutral, see `profiles/README.md`.
6. Move the steering slider quickly from end to end about ten times. Expected: the ESP32 does not reset (no new "Firmware ..." line with "uptime at hello" near 0, no "Last reset: BROWNOUT"). A reset here means the servo's current reaches the ESP32's supply: check the wiring against `wiring.md`.

## T5: ESP32 watchdog, measured (commands paused, USB stays connected)

1. Sliders on, throttle slider to about 500. Wheels spin.
2. Turn on **Pause commands**.

Expected: wheels stop, state `FAILSAFE`, steering and ESC both 1500 µs. The app shows "FAILSAFE seen X ms after pausing". **X must be about 250 to 360 ms** (250 ms watchdog + up to 100 ms status interval + USB latency).

3. Turn **Pause commands** off with the throttle slider still at 500.

Expected: state `LOCKED`, **wheels stay stopped** (throttle latch). Move the throttle slider to 0: state `ACTIVE`. Throttle works again.

## T6: USB unplugged while driving (gate per car)

1. Sliders on, throttle about 500, wheels spin.
2. Pull the USB cable at the phone.

**Option A (phone power):** the ESP32 turns off and sends no pulses, so the **ESC's own signal-loss behavior** decides. This is the same as the phone shutting down or its battery running empty.

- Expected: the motor stops and stays stopped. **Write down the time** (slow-motion video, see the tip below).
- **Fail, stop using option A on this car:** the motor keeps running, stutters, or starts again by itself. Use option B for this car (the ESP32 watchdog then handles a pulled cable), or an ESC that stops on signal loss.
- For comparison: the ESP32 watchdog (option B) stops it in about 250 ms. If this ESC takes much longer, over about 1 s, treat that as a reason for option B before the car drives on the ground.

3. Plug the cable back in with the throttle slider still at 500.

Expected (A): the ESP32 starts fresh ("uptime at hello" near 0 s, "Last reset: power on / EN pin"), the app sends the config: `ARMING` for 2 s, then `LOCKED`. **The wheels stay stopped** until the throttle slider goes to 0.

**Option B (car power):** expected after step 2: **the motor stops within about 250 ms** (ESP32 watchdog). The ESP32 stays on, since it runs from the car. After step 3: the app reconnects. The "uptime at hello" keeps growing (the ESP32 did not reboot) and the config is still OK. State `LOCKED`: **the wheels stay stopped** until the throttle slider goes to 0.

Tip for timing: film the wheel and the phone screen with slow-motion video (240 fps = about 4 ms per frame).

## T7: app killed while driving

1. Sliders on, throttle about 500, wheels spin.
2. Kill the app hard: Android Settings > Apps > RC Sim Bridge > **Force stop**, or from a PC: `adb shell am force-stop io.github.rcsimbridge` (over Wireless debugging, since the USB port is in use).

Expected: wheels stop within about 250 ms (ESP32 watchdog, USB still plugged in). Force stop kills the process without any cleanup, so this tests the ESP32 alone.

3. Open the app again (Connect if needed).

Expected: `LOCKED` or `ACTIVE` with neutral. Sliders are off after a restart, the wheels do not move. **Also note whether the ESP32 rebooted** ("uptime at hello" near 0). It should not: the phone keeps the USB power on when an app dies. If it did reboot with option A, the phone switched the USB power off, and the stop in step 2 came from the ESC, not from the ESP32 watchdog. Report that.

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

First car, full run. Power: A (phone) or B (car, note the UBEC volts).

| Test | Date | Car / ESC | Board / USB chip | Phone / Android | Power | Result | Notes (times, RTT) |
|---|---|---|---|---|---|---|---|
| T0 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T1 | 2026-12-11 | none | PC (native build) | none | none | pass | 6/6, run during development |
| T2 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T3 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T4 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | brushless car: all sliders correct. A Hobbywing 1060 drove forward on the brake side too, and did the same on a normal RC receiver: ESC defective |
| T5 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T6 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T7 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T8 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T9 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T10 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | reported by the tester, no numbers recorded |
| T11 | 2026-12-12 | not recorded | classic DevKit / CP210x | S24 Ultra / 16 | A | pass | from app screenshots 2026-12-11: USB RTT avg 4.1 to 7.0 ms, max 33.8 ms, 0 rx errors |

Every other car: the car-dependent tests.

| Test | Date | Car / ESC | Power | Result | Notes (T6: stop time) |
|---|---|---|---|---|---|
| T0 | | | | | |
| T3 | | | | | |
| T4 | | | | | |
| T6 | | | | | |
