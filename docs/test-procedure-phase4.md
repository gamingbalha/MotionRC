# Phase 4 test procedure: motion

Goal: the car's movement arrives on the PC with the right direction, size and timing, and stops safely when the link dies.

**The SimHub part is not built yet.** M1 to M5 need only the phone and the PC, no car, no ESP32 and no motion rig.

## Setup

- Install the new app. The firmware did not change.
- Hold the phone as on the car: **back camera to the front**. For another position set `motion.forward` first (`profiles/README.md`).
- `dotnet run --project rig/RcSimBridge.Rig -- run` and watch the "Motion" lines.

## M1: logic unit tests (PC, no hardware)

`dotnet test rig` (33 tests) and, in `android`, `./gradlew testDebugUnitTest` (27 tests). Already run during development.

## M2: level calibration

| Do | Expected |
|---|---|
| Start `run` while you move the phone | "OFF, waiting for the car to stand still" |
| Put it down, do not touch it for 2 seconds | All values near 0. Note how far surge, sway and heave wander (below 0.1 is good). |
| Tilt the phone, hold it still against something, press **L** | After about a second everything is near 0 again |

## M3: directions

Start level, then make one movement at a time. Seen from the car, camera = front.

| Do | Expected |
|---|---|
| Camera up (like driving up a hill) | pitch positive |
| Right side down | roll positive |
| Turn to the left on the table | yaw positive while turning, then 0 |
| Push forward quickly | surge first positive, then negative when it stops |
| Push to the left quickly | sway first positive, then negative |
| Lift quickly | heave first positive, then negative |
| Hold it tilted, still | surge and sway stay near 0: gravity is removed |

## M4: rate and delay

Read for one minute: sensors per second (about 100), lost, "sensor to PC", and "output ... after the movement" (should equal `delay_ms`). Set `delay_ms` to your V4 median from Phase 3.

Then check that the sensors do not disturb control: "max gap" as in V5.

## M5: the link dies

Tilt the phone and hold it. Close the app, or switch the phone's Wi-Fi off. Expected: "OFF, sensor data stopped", no values. Connect again: the values come back smoothly.

## Results

| Test | Date | Phone / Android | Result | Notes |
|---|---|---|---|---|
| M1 | 2026-12-13 | none | pass | rig 33/33, Android 27/27, run during development |
| M2 | | | open | |
| M3 | | | open | |
| M4 | | | open | |
| M5 | | | open | |

## Emulator check (done during development, no hardware)

App and rig program together, Android emulator (API 37): 100 packets per second, 0 lost, output 80 ms after the movement with `delay_ms` 80. A simulated push forward gave positive surge and, as it did not end, slowly turned into pitch (see "Motion" in `rig/README.md`). Closing the app switched the motion off, after a restart it came back.

Not covered: real sensors, vibration of a real motor, rotation around the other axes (only simulated in the unit tests).
