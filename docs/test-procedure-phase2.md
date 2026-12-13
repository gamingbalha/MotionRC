# Phase 2 test procedure: network control and the phone watchdog

Goal: prove the second independent failsafe. **When the network link dies, the phone sends neutral within `phone_net_timeout_ms` (300 ms), and the throttle stays at 0 until the pedal is released.** Also measure the Wi-Fi link (RTT, loss, gaps).

Do the Phase 1 procedure first. Phase 2 builds on a working USB link and ESP32 watchdog.

## Setup

- **Car on a stand, wheels off the ground.** Tests N5 to N11 spin the wheels.
- Phase 1 setup (ESC, ESP32, power, firmware), app updated to the Phase 2 version.
- PC and phone in the same Wi-Fi (5 GHz if possible). Note the band and router model in the results.
- Rig program built (see `rig/README.md`, needs the .NET 10 **SDK**), wheel and pedals connected, input mapping set up.
- Profile unchanged: max throttle 30 %, network timeout 300 ms.
- Phone charged (with power option A it also powers the ESP32 and cannot charge).
- **Samsung (and other phones that stop background apps):** set Settings > Apps > RC Sim Bridge > Battery to **Unrestricted**. The bridge runs as a foreground service and should not need it, but some phone makers stop background apps anyway (community knowledge, for example dontkillmyapp.com, not seen with this app yet). N11 checks this.
- **More than one car:** do this procedure with one car. On every other car, push its profile (`rig run --profile profiles/<car>.json`) and repeat **N4** (direction).

## N1: logic unit tests (PC, no hardware)

```
cd android
./gradlew testDebugUnitTest
cd ..
dotnet test rig
```

Expected: Android 15 tests pass (4 USB protocol, 4 UDP vectors, 7 network watchdog / latch / owner), rig 9 tests pass. The watchdog tests cover the boundary: still driving at 299 ms, neutral at 300 ms.

Already run during development (see the results table). Run it again only after changing code. On a network share Gradle may refuse to build: see "Network drives" in the main README.

## N2: connect

1. Open the app on the phone. It shows "Listening on <IP> port 47100" and "mDNS: RC Sim Bridge <model>".
2. On the PC: `dotnet run --project rig/RcSimBridge.Rig -- run` (no `--phone`).

Expected: the rig finds the phone by itself, then shows `Phone: DRIVING`, `profile confirmed`. The app shows "Controller: /<PC IP>:<port>" and the profile line ends in "(from PC)". **If mDNS finds nothing:** try `--phone <IP>`. If that works, mDNS is blocked (firewall, or a router that filters multicast, common on guest networks). Note it.

## N3: automated network checks over the real Wi-Fi

Stop the rig program (Ctrl+C). On the PC (Python 3.8+, no extra packages):

```
python tools/phone_net_check.py <phone IP> --wheels-off-ground
```

It acts as a rig and checks 13 rules from the phone's answers: profile push, throttle latch at start, network timeout, latch after the timeout, lost / late packets, rejecting a broken profile, takeover by a second PC. It sends at most 15 % throttle (and the ESP32 caps that again at 30 % of its range).

Expected: `13/13 passed`. Note the "network timeout ... reported X ms" value: **X should be about 300 to 450 ms** (300 ms timeout + up to 100 ms until the next status + Wi-Fi). Note the RTT line.

## N4: input mapping and direction (wheels off the ground, arm first)

1. `dotnet run --project rig/RcSimBridge.Rig -- run`, Input line shows the values.
2. Turn the wheel left: the car's wheels steer **left**. If they steer right, set `"steering": { "reverse": true }` (the servo side, not `input.steering.invert`).
3. Pedals: throttle and brake go from 0.000 at rest to 1.000 fully pressed.

## N5: start with the pedal pressed

1. Stop the rig. Press the throttle pedal and keep it pressed.
2. Start the rig.

Expected: the rig shows "NOT ARMED", **the wheels stay stopped**, also with the brake held. Press both pedals fully for a second and release both, then press the throttle: the wheels spin (slowly, 30 % limit).

## N6: rig program killed while driving

1. Throttle at about half, wheels spin.
2. Kill the rig without cleanup: Task Manager > the `dotnet` / `rig` process > **End task** (or close the console window).

Expected: **the wheels stop within about 300 to 400 ms.** The app shows `Network: NET_TIMEOUT | THROTTLE LATCHED`.

3. Keep the pedal pressed and start the rig again.

Expected: profile confirmed, the rig shows "NOT ARMED", **wheels stay stopped** until you arm (press both pedals fully, release both).

Tip for timing: film the wheel and the PC screen together with slow-motion video (240 fps = about 4 ms per frame), from the moment the console window disappears to the moment the wheel stops.

## N7: PC loses the network while driving

1. Throttle at about half, wheels spin.
2. Turn the PC's Wi-Fi off (or pull its network cable).

Expected: wheels stop within about 300 to 400 ms, app shows `NET_TIMEOUT`. Turn Wi-Fi back on with the pedal pressed: the wheels stay stopped until the pedal is released.

## N8: phone loses the network while driving

1. Throttle at about half, wheels spin.
2. On the phone, turn on airplane mode (or turn Wi-Fi off).

Expected: wheels stop within about 300 to 400 ms. The USB link and the ESP32 keep running (state `ACTIVE`, ESC 1500 µs). Turn Wi-Fi back on: the phone usually gets the same IP and the link resumes, latched. If the IP changed, restart the rig with the new IP.

## N9: wheel or pedals unplugged while driving

1. Throttle at about half, wheels spin.
2. Pull the wheel's (or the pedals') USB cable at the PC.

Expected: **the wheels stop at once** (the rig sends neutral, no timeout needed). The rig shows "SENDING NEUTRAL" with the reason. Plug it back in and do not touch it: the rig shows "NOT ARMED", **the wheels stay stopped the whole time**, also while the wheel calibrates. Press both pedals fully for a second and release both, then press the throttle: the wheels spin. Repeat with one pedal pressed while plugging in: the wheels stay stopped until you arm.

## N10: Ctrl+C

1. Throttle at about half, wheels spin.
2. Press Ctrl+C in the rig window.

Expected: the wheels stop at once ("Stopped, neutral sent"). The app shows `NET_TIMEOUT` after 300 ms.

## N11: phone screen off and app in the background

1. Rig running, throttle at about 20 %.
2. Turn the phone screen off. Wait 5 minutes. Then press Home on the phone and open another app for a minute.

Expected: the wheels keep turning the whole time (the bridge runs as a foreground service with a "RC Sim Bridge is running" notification). The rig shows `Sending ~100 /s`, `DRIVING`, and the RTT and max gap stay close to the values before. **If the RTT or the max gap grows a lot with the screen off,** the phone saves Wi-Fi power despite the Wi-Fi lock: note the phone model and Android version.

Also check that the ESP32 did not reboot meanwhile: the app's "uptime at hello" is not near 0 (a reboot sends a new hello). With power option A, a phone that switched its USB power off in standby would reboot the ESP32. (My guess at a possible failure, not seen on any phone so far: this checks it.)

## N12: range walk (throttle 0)

1. Rig running, pedals at rest (throttle 0), the app on screen.
2. Carry the car slowly away from the router. Watch the rig's RTT, Loss and max gap lines.

Expected: note where the max gap first goes above 100 ms, and where the phone reports `NET_TIMEOUT`. Walk back: `DRIVING` again, with the latch released at once because the throttle is 0.

## N13: link quality baseline

Rig running for 5 minutes, pedals at rest, car near the router. Note:

- RTT min / avg / max (rig "RTT" line)
- Loss PC to phone in %, late packets, status packets lost
- Largest "max gap" seen
- Phone to ESP32 USB RTT (rig "Phone" line)

If you can, repeat on 2.4 GHz and on 5 GHz.

## Results

| Test | Date | PC / Wi-Fi band / router | Phone / Android | Result | Notes (times, RTT, loss, gaps) |
|---|---|---|---|---|---|
| N1 | 2026-12-11 | PC only | none | pass | Android 15/15, rig 9/9, run during development |
| N2 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N3 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | passed with the phone's IP |
| N4 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N5 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N6 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N7 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N8 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N9 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | passed after adding settle_ms 10000 (G29 calibration moved the pedal axes) |
| N5, N6, N9 again | | | | open | arming replaced `settle_ms` on 2026-12-13, repeat with the wheels off the ground |
| N10 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | passed after the SDL signal handler fix |
| N11 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |
| N12 | | | | open | Wi-Fi covers the whole house, needs a larger area |
| N13 | 2026-12-12 | not recorded | S24 Ultra / 16 | pass | reported by the tester, no numbers recorded |

## Emulator check (done during development, no hardware)

Android emulator (API 37 image) with a UDP port redirect (`adb emu redir add udp:47100:47100`), rig program and `tools/phone_net_check.py` against `127.0.0.1`:

- `phone_net_check.py`: the first run found two bugs (fixed): the timeout latch was only reported once packets came back when no ESP32 was connected, and the loss counters carried over from the previous PC. After that, 13/13 passed in three runs. Network timeout reported 318, 319 and 350 ms after the last packet. RTT about 10 ms (the Python script's timer granularity, the rig program measures 1 to 3 ms).
- On that first run the first answer took more than 0.5 s. It did not happen again (first answer after 5 to 16 ms). Probably the emulator's network setup, not verified.
- Rig program: 100 packets/s, `DRIVING`, profile confirmed, RTT 1 to 3 ms, max gap 14 to 16 ms.
- Not covered by the emulator: mDNS discovery, USB / ESP32, real Wi-Fi, the wheel.
