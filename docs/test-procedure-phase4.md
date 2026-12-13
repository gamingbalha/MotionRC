# Phase 4 test procedure: motion

Goal: the car's movement arrives in SimHub with the right direction, size and timing, and stops safely when the link dies.

M1 to M7 need only the phone and the PC, no car and no ESP32. **M6 and M7 use SimHub's virtual output, not a real motion rig.**

## Setup

- Install the new app. The firmware did not change.
- Hold the phone as on the car: **back camera to the front**. For another position set `motion.forward` first (`profiles/README.md`).
- `dotnet run --project rig/RcSimBridge.Rig -- run` and watch the "Motion" lines.

## M1: logic unit tests (PC, no hardware)

`dotnet test rig` (38 tests) and, in `android`, `./gradlew testDebugUnitTest` (27 tests). Already run during development.

## M2: level calibration

| Do | Expected |
|---|---|
| Start `run` while you move the phone | "OFF, waiting for the car to stand still" |
| Put it down, do not touch it for 2 seconds | All values near 0. Note how far surge, sway and heave wander (below 0.1 is good). |
| Tilt the phone, hold it still against something, press **L** | After about a second everything is near 0 again |

## M3: directions

Hold the phone upright with the **screen facing you**, as if you sat behind the car: the camera is the front. Keep it still, press **L** and wait until pitch is near 0. Then make one movement at a time.

Surge, sway and heave are accelerations, not speed: every push shows the opposite sign when it stops. The display updates only 4 times per second, so push sharply and stop gently.

| Do | Expected |
|---|---|
| Camera up (like driving up a hill) | pitch positive |
| Right side down | roll positive |
| Turn to the left on the table | yaw positive while turning, then 0 |
| Push forward quickly | surge first positive, then negative when it stops |
| Push to the left quickly | sway first positive, then negative |
| Lift quickly | heave first positive, then negative |
| Hold it tilted, still | surge and sway stay near 0: gravity is removed |
| On the car: speed up, then keep the speed | surge positive, then back to about 0 (it may stay slightly negative, above -0.1) |

## M4: rate and delay

Read for one minute: sensors per second (about 100), lost, "sensor to PC", and "output ... after the movement" (should equal `delay_ms`). Set `delay_ms` to your V4 median from Phase 3.

Then check that the sensors do not disturb control: "max gap" as in V5.

## M5: the link dies

Tilt the phone and hold it. Close the app, or switch the phone's Wi-Fi off. Expected: "OFF, sensor data stopped", no values. Connect again: the values come back smoothly.

## M6: SimHub directions, without the phone

**Before you enable motion: make sure no real rig can move.** In SimHub, Motion > Platform Config., switch off the real controller and leave only "Testing virtual output" on.

1. Start `dotnet run --project rig/RcSimBridge.Rig -- simhub-test`. SimHub's title must change to "RC Sim Bridge" and the bottom line to "Running".
2. Enable motion in SimHub and start the test again. SimHub holds neutral for some seconds first if its safety delay is on.
3. Open Tools > "Open effective motion simulator orientation view" and compare it with the text in the terminal. Yaw shows only in Tools > "Open game data view".

| Terminal says | Expected on a platform with left and right actuators |
|---|---|
| pitch: nose up, then down | both sides move together |
| roll: right side down, then left | left and right move against each other |
| surge: speeding up, then braking | both together, the same direction as nose up, then nose down |
| sway: pushed to the left (left turn), then right | against each other: first the left side up (the seat leans outward, to the right), then the right side up |
| heave: up, then down | both together |
| yaw | nothing on a 2 axis platform |

## M7: SimHub with the phone

`rig run`, level, motion enabled on the virtual output only. Tilt and push the phone as in M3. Then, while it is tilted, close the app: the output must go back to the middle smoothly. Same with Ctrl+C in `rig run`.

## Results

| Test | Date | Phone / Android | Result | Notes |
|---|---|---|---|---|
| M1 | 2026-12-13 | none | pass | rig 36/36, Android 27/27, run during development |
| M2 | 2026-12-13 | S24U/16 | pass | Everything working as Expected |
| M3 | 2026-12-13 | S24U/16, truck | repeat | Surge and sway stayed negative after speeding up: recorded +0.73, then -0.2 m/s² for 2 s with a false pitch of 1°. Fixed. Second recording, forward: +1.08, steady about -0.03, stopping -1.19: correct. Left turn by hand: yaw positive, but then 2.7° false pitch at rest. Fixed too, **turn, roll, sway and heave to repeat** |
| M4 | | | open | |
| M5 | | | open | |
| M6 | 2026-12-13 | none | yes | SimHub 9.13.5, 2 axis seat mover, SMC3 off, only the virtual output: all axes correct. Sway was mirrored first, fixed |
| M7 | | | open | |

## Emulator check (done during development, no hardware)

App and rig program together, Android emulator (API 37): 100 packets per second, 0 lost, output 80 ms after the movement with `delay_ms` 80. A simulated push forward gave positive surge and, as it did not end, slowly turned into pitch (see "Motion" in `rig/README.md`). Closing the app switched the motion off, after a restart it came back.

SimHub's own "telemetry receiver tester" showed every packet of `simhub-test` as valid.

M6, first peak of each movement, sampled about once per second, so the real peaks are a bit higher (50 % = middle):

| Movement | Platform | Left | Right |
|---|---|---|---|
| pitch, nose up 10° | nose up 2.6° | 68 % | 68 % |
| roll, right side down 10° | right down 2.5° | 60 % | 40 % |
| surge, speeding up 5 m/s² | nose up 1.7° | 61 % | 61 % |
| sway, left turn 5 m/s² | right down 0.9° | 54 % | 46 % |
| heave, up 5 m/s² | both up | 54 % | 54 % |
| yaw, left 60 °/s | none, the game data view turns left | 50 % | 50 % |

Not covered: real sensors, vibration of a real motor, rotation around the other axes (only simulated in the unit tests).
