# Safety: known risks and what we do about them

State 2026-12-18. Written by AI (Claude), not reviewed by a safety engineer. This list is not complete.

> **Do not drive near people.** Known gaps are still open (see "Not solved yet"). Test with the wheels off the ground first, then in an empty, closed area.

**Found a problem, or just not sure? Please [open an issue](https://github.com/gamingbalha/MotionRC/issues) without hesitation.** Small things, odd behavior and "maybe it was my fault" count too. Helpful: what happened, car and ESC, phone, ESP32 board, and the "Last reset" line in the app. Leave out passwords and your location.

## Covered today

Each test was passed on one setup only (classic ESP32 DevKit, Samsung S24 Ultra, phone power). Repeat them on your own hardware: [Phase 1](test-procedure-phase1.md), [Phase 2](test-procedure-phase2.md).

| Risk | What happens | Test |
|---|---|---|
| The app crashes or stops sending | The ESP32 sets throttle to neutral after 250 ms without a command | T5, T7 |
| The PC program crashes, or the Wi-Fi drops | The phone sets neutral by itself after 300 ms without a packet | N6 (to repeat with the new arming), N7, N8 |
| The USB cable is pulled, phone power | The ESP32 loses power and the pulses stop. Only the **ESC's own reaction to a lost signal** stops the motor | T6, **once for every car** |
| The ESP32 restarts while driving | The pulses stop. Afterwards the throttle stays locked until it was at 0 once | T9 |
| The link comes back while the pedal is pressed | The throttle stays locked until it was at 0 once | N6, N7, N8 |
| Wheel or pedals are unplugged, or a pedal is stuck at the start | The PC sends neutral, and both pedals must be pressed and released again | N5, N9 (both to repeat with the new arming) |
| Too much speed on the first drive | `max_throttle_pct` limits forward throttle, 30 % by default. **Reverse is not limited by it** | T4 |

## Not solved yet, planned

| Risk | Today | Plan |
|---|---|---|
| **The ESP32 firmware hangs** | The last pulse, also full throttle, stays on until the chip restarts after about **5 s** | Step 1: shorten the internal watchdog to about 500 ms. Step 2: a separate watchdog chip on the [PCB](pcb-concept.md) |
| The ESP32 crashes again and again | The app shows the last reset reason, nothing else happens | Safety Limiter (below), a crash log, and an ESP32 test program |
| **Wrong profile for the car** | The phone loads its last profile at the start. If neutral is different, the car can drive off | No pulses at all until a profile is confirmed |
| No emergency stop | Release the pedals or stop the program | A wheel button or key that stops all pulses at once |
| Full speed in reverse | Limited only by the pulse range in the profile | The Safety Limiter covers reverse too |
| Someone else in the network takes control | No protection. Use only a network you trust | Pairing and encryption (Phase 6) |

### Safety Limiter (planned)

* It switches on **automatically** after every unexpected ESP32 restart, and when the watchdog chip fails its test.
* It limits forward **and** reverse to a speed at which you can still catch the car. The setup wizard finds that value for each car.
* It only switches off with a button (on the PC screen or a button you choose), and only while **no pedal is pressed**. Releasing the pedals alone does not switch it off.
* Side effect: on many ESCs brake and reverse share the same signal, so the limit can also make the brake weaker.

## Not covered

* **The ESC itself fails**, for example at full throttle. No signal can stop it then, only cutting its power. A cutoff between battery and ESC is planned as an option. It cannot be a standard part, because connectors and currents differ from car to car.
* **A car that is still rolling.** Every failsafe here stops the motor, none of them brakes. The car rolls on, longer when it goes downhill.
* **A stuck or broken steering servo.**
