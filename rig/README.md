# Rig program

Reads the wheel and pedals on the Windows PC and sends them to the phone on the car, 100 times per second over UDP. Also pushes the car profile to the phone and shows live link statistics. `rig video` shows the phone's camera.

## Needs

- Windows 10 or 11 (64 bit).
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build and run from source).
- A wheel and pedals that Windows sees as a game controller (check with Win+R, `joy.cpl`).
- PC and phone in the same network. Wi-Fi on 5 GHz is strongly recommended (2.4 GHz is crowded and slower). A cable from the PC to the router is best.

## Run

All commands from the **repo root**, so the default profile path `profiles/default.json` is found.

```
dotnet run --project rig/RcSimBridge.Rig -- axes
dotnet run --project rig/RcSimBridge.Rig -- run
dotnet run --project rig/RcSimBridge.Rig -- run --phone 192.168.1.50
dotnet run --project rig/RcSimBridge.Rig -- run --profile profiles/mycar.json
```

- `dotnet run --project <folder>` builds the program if needed and starts it. Everything after `--` goes to the program, not to `dotnet`.
- `axes` shows every connected controller with the live value of each axis. Use it to fill in the profile's `input` section.
- `run` drives the car. Without `--phone` it searches the phone via mDNS for 3 seconds. With `--phone` it uses the IP address the app shows ("Listening on ..."), port 47100 unless you give one (`192.168.1.50:47100`).
- `run --video` also opens the video window, see [Video](#video).
- **Ctrl+C** stops and sends neutral at once. Closing the window also works: the phone then sends neutral after its network timeout (300 ms).

**Windows firewall:** the first start may show a firewall prompt. Allow it for **private** networks. mDNS (UDP port 5353) and the status packets from the phone need it. If no phone is found and no status arrives, the firewall is the first suspect; `--phone <ip>` still needs the status packets to get through.

## Set up the input mapping

1. Run `axes`. Turn the wheel and press each pedal, note the device name and axis number of each.
2. In your profile, `input` section (field reference: [`profiles/README.md`](../profiles/README.md)):
   - `device`: part of the device name, for example `"CSL DD"` or `"pedals"`. It must match **exactly one** connected controller. Empty works only when a single controller is connected. If it matches none or several (wheel base, pedals, handbrake, shifter often share a brand name), the program sends neutral and names the problem on the Input line.
   - `axis`: the number from `axes`.
   - `invert`: for pedals, `axes` shows the value at rest. At rest it must be **-32768**. If your pedal rests at **32767**, set `"invert": true`.
   - `deadzone`: 0.02 to 0.05 hides pedal noise at rest.
   - `curve`: 1.0 is linear. Above 1 gives finer control at small throttle.
3. Set the wheel's rotation (for example 540 degrees) in the wheel's driver software. The program uses the full axis range.
4. Start `run` and check the "Input" line: steering left is negative, pedals go from 0.000 to 1.000.

Pedals that share one combined axis (an old Windows option for some wheels) are not supported. Switch to separate axes in the wheel's driver software.

## What the screen shows

| Line | Meaning |
|---|---|
| Devices | controllers found (rescanned every second, so plugging in later works) |
| Input | mapped values: steering -1..1, throttle and brake 0..1 |
| Throttle held at 0 | the rig's own latch: after start and after a device was missing, throttle stays 0 until you release the pedal |
| Sending | control packets per second (should match the profile, 100) |
| Phone | the phone's state (`DRIVING`, `NETWORK TIMEOUT`, ...), USB to the ESP32, ESP32 state and whether it runs the profile's calibration |
| profile | `confirmed` once the phone has the profile this run pushed |
| phone throttle latch ON | the phone's own latch (after a network timeout): release the pedal |
| steering / ESC µs | the pulses the ESP32 really outputs right now |
| RTT | PC to phone and back over Wi-Fi, last / min / avg / max of the last 50 pings (5 per second) |
| Loss | control packets that never arrived or arrived late, status packets lost, largest gap between packets in the last second |

## Video

```
dotnet run --project rig/RcSimBridge.Rig -- video
dotnet run --project rig/RcSimBridge.Rig -- video --latency
dotnet run --project rig/RcSimBridge.Rig -- video --check 300
```

- Turn on **Video to the PC (camera)** in the app first. The phone sends video only to the PC that controls the car, so `run` must be running too.
- `video` opens the window. Keys: **S** statistics on / off, **F** full screen, **Esc** close.
- `--latency` measures the real delay from light to screen: the window switches between black and white about once per second and the phone films it. Steps: [`docs/test-procedure-phase3.md`](../docs/test-procedure-phase3.md), V4.
- `--check 300` opens no window, receives 300 frames and prints the numbers.
- Size, frame rate, data rate and rotation are in the profile's `video` section.
- Video runs in its own process with its own UDP port (47101). If it hangs or crashes, the control program keeps running.

| Value in the window | Meaning |
|---|---|
| fps | frames shown per second / frames per second the camera was set to |
| lost | frames dropped because a packet was missing (the picture holds until the next key frame) |
| Camera to PC | delay from the capture to the PC's graphics card, **without** the monitor |
| encode, decode | the phone's and the PC's share of it |
| RTT | packet time to the phone and back |
| PHONE HEAT LEVEL | only shown when Android reports that the phone is getting hot (1 to 6) |

## Motion

`run` turns the phone's motion sensors into the car's movement and shows it on the "Motion" line, and sends it to SimHub.

| Value | Positive means | Unit |
|---|---|---|
| surge, sway, heave | the car speeds up forward, to the left, upward (gravity removed) | m/s² |
| pitch, roll | nose up, right side down, against the resting position | degrees |
| yaw | turning left | degrees per second |

Order of the steps: level calibration at rest, remove gravity, turn into the car's axes, scale and limit, low-pass filter, delay. Settings: `motion` section in [`profiles/README.md`](../profiles/README.md).

- **After the start the car must stand still for a second**, on level ground. Until then motion is off. Press **L** to do it again.
- **No sensor data for 0.2 s: the motion fades to zero within half a second.** It never holds the last value and never jumps.
- "sensor to PC" is the time from the phone's sensor to this program. "output ... after the movement" is the full delay including the filter, it should equal `delay_ms`.
- **Ctrl+C:** the car gets neutral first, then the motion fades to zero.
- "Up" comes from the gyroscope, gravity corrects it only slowly while the car moves (20 s), and quickly (0.5 s) once it has stood still for half a second. The phone's own orientation is not used: on the truck it took speeding up for tilt, and surge then stayed negative at steady speed.
- An acceleration of many seconds, for example a long circle, still slowly turns into tilt, and a little of the opposite value stays afterwards. No accelerometer can tell the two apart.

### SimHub

Needs SimHub 9.11.5 or newer (tested with 9.13.5) on the same PC, and its motion addon for a motion rig. There is nothing to install or to select:

1. `run` registers `simhub/rc-sim-bridge.simdef` at SimHub (a small file in `%LocalAppData%\SimHub\ExternalSims\Registrations`).
2. SimHub sees the running program `rig` and switches to the game "RC Sim Bridge".

`dotnet run --project rig/RcSimBridge.Rig -- simhub-test` sends slow test movements, one axis after the other, without phone and car. **If motion is enabled in SimHub, a connected motion rig moves.**

Available effects: pitch, roll, surge, sway, heave, and yaw rate. Effects that need speed, wheels or an engine are not available: the phone does not measure them. Our limits are only the first barrier. Set up the gains and limits of your platform in SimHub too.

SimHub's "External Sim Integration" is still called beta by its authors. The packet is 79 bytes over UDP. SimHub does not document it on its website, the definition editor (Settings > "Enable simulations telemetry definition authoring tools") generates the layout from the `.simdef` file. Change the fields only there, then update `SimHub.cs`; a test checks that both agree. SimHub counts pitch nose down and yaw rate to the right as positive, the program converts that. For sway the generated code says "positive is an acceleration to the right", but in SimHub 9.13.5 the effect "Sway to roll" set to "Lean outward when cornering" then leans inward. So the program sends sway positive to the left. If a later SimHub version leans the wrong way, change the effect's direction there.

## Safety behavior

- A mapped device or axis missing (unplugged, wrong name or number): the program sends **neutral**, never a guessed value.
- When a controller is connected (start or re-plug), the program sends neutral for `input.settle_ms` (10 s) while the device starts up. The Input line shows "waiting ... to settle".
- After that, the throttle stays at 0 until the pedal is seen released. This also covers the program start with the pedal pressed.
- The phone has its own watchdog and latch (`protocol/PROTOCOL.md` 2.3). If this program hangs, crashes or loses the network, the phone sends neutral after `phone_net_timeout_ms`.
- Only one PC controls the car: the last one that sent a profile. Starting the program on a second PC takes over.

## Tests

```
dotnet test rig
```

Runs the protocol test vectors (the same bytes as the Android tests), the axis mapping, the device matching, the throttle latch, loading `profiles/default.json`, putting video frames together, the delay measurement, and the motion processing with a simulated phone on a car, and the SimHub packet.
