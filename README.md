# RC Sim Bridge

> **Beta, work in progress.** This is a prototype, not a finished product. Parts are untested or missing, and anything can still change. See [what works and what does not](#status).

> **Written entirely by AI.** All code and documentation in this repository was written by an AI (Claude, by Anthropic). The idea, the decisions and the hardware tests are by Ben Kasdaoui. It can contain mistakes: keep that in mind before you let it control a real vehicle.

Drive a real RC car from a motion sim rig. An Android phone on the car is the "brain", a Windows PC at the rig runs the control program, and a motion platform moves like the car via SimHub.

> **Safety first.** An RC car at full throttle can hurt people and break things. Test with the **wheels off the ground** until every failsafe test in `docs/` passes. The default profile limits forward throttle to 30 %. Known risks and open gaps: [`docs/safety.md`](docs/safety.md).

## Architecture

```
[Sim rig PC, Windows]                          [RC car]
 wheel / pedals                                 Android phone (this app)
        |                                         camera, IMU, Wi-Fi
  rig program (/rig)  <== UDP (LAN) ==>           network watchdog
        |                                               |
   SimHub (External Sim                            USB OTG (serial)
   Integration) --> motion rig                          |
                                                   ESP32 (/firmware)
                                                   servo pulses + watchdog
                                                        |
                                                   ESC (throttle) + steering servo
```

## Safety and problems

[`docs/safety.md`](docs/safety.md) lists the risks we know, what already protects against them, and what is **not solved yet**. Please read it before the first drive.

**Did something go wrong, or behave oddly? [Open an issue](https://github.com/gamingbalha/MotionRC/issues) without hesitation**, also for small things or if you are not sure.

## Status

State on 2026-12-13. "Works" means tested on one setup: classic ESP32 DevKit, Samsung S24 Ultra (Android 16), Logitech G29, Windows 11.

**Works**

- Driving a real RC car with wheel and pedals over the local Wi-Fi
- Both failsafes: the ESP32 watchdog and the phone's network watchdog set neutral when a link dies
- Live video from the phone to the PC: 720p at 60 fps, 83 ms median delay from light to screen
- Motion data to SimHub: all directions are correct on SimHub's **virtual** platform with generated test movements

**Built, but not fully tested**

- Arming with both pedals (new): passes the unit tests, not yet tried with real pedals and a car
- Motion from the phone on the car: forward and braking are correct in a recorded drive. Turning, roll, sideways and up / down movement, a lost link and the complete chain from phone to SimHub are still open
- Driving at the edge of the Wi-Fi range
- ESP32-S3 boards and powering the ESP32 from the car: supported in the firmware and docs, never tested on hardware

**Does not work yet**

- A **real motion platform** has never been connected. Do not sit on one with this software yet
- Display modes (16:9, 48:9, VR)
- Driving over the internet
- Encryption and pairing: control and video are unprotected, so use only a network you trust

| Phase | Content | State |
|---|---|---|
| 1 | ESP32 firmware + USB link, Android app skeleton, watchdog tests | **done, hardware tests passed** |
| 2 | Rig program (C#), SDL input, profiles, UDP control, mDNS, phone network watchdog | **done, hardware tests passed except the range walk (N12); start and reconnect tests (N5, N6, N9) to repeat with the new arming** |
| 3 | Low-latency video phone to PC, delay measurement | **done, hardware tests passed** |
| 4 | IMU to SimHub, filtering, video / motion sync | built, output tested with SimHub's virtual platform, **tests with the phone partly open** |
| 5 | Display modes (16:9, 48:9, VR) | not started |
| 6 | Remote networking (Tailscale) | not started |

### Future ideas

Planned for after the complete build works, not started:

* **Setup wizard:** an interactive guide for the first install and the general settings, plus one for each vehicle. It moves one thing at a time, asks simple questions such as "Are the wheels turning forward or backwards right now?", and works out the settings from the answers: which axis is which pedal, what must be inverted, how the servo and the ESC are set up.
* **Camera controls:** flashlight and camera change from the PC, the front camera automatically while reversing, and the picture in all four directions (0, 90, 180, 270 degrees) at the press of a button, so the phone can be mounted any way round. Today the direction is only a value in the profile (`video.rotate_deg`).
* **Car lights:** the ESP32 drives the car's LEDs: indicators, brake light, reverse light, low and high beam.
* **Speak mode:** talk from a microphone at the PC through the phone's speaker, and back.
* **Configurable buttons:** assign any wheel button or key to push to talk, indicators, lights and more.
* **Own PCB:** one board for servos, car lights, cameras and phone charging. Concept, not designed yet: [`docs/pcb-concept.md`](docs/pcb-concept.md).
* **Phone battery on the PC:** the rig program shows the phone's battery percentage and charging state.
* **Receiver input:** the board also takes a normal RC receiver, switchable between receiver, ESP32, or hybrid (the ESP32 passes the receiver's signals through or changes them first, for example for traction control).
* **Driving aids:** simple traction control (gradual throttle) and a steering gyro, both adjustable.
* **ESC deadzone setup:** the wizard finds where the ESC starts to move, so the car reacts at once.
* **Safer start:** no arming before the PC sends the chosen profile; without the PC, choose the profile in the app and arm by hand.
* **Emergency stop:** a mappable key or wheel button that disarms at once.
* **Faster stop after an ESP32 hang:** if the firmware itself hangs, the last pulse stays on until the chip restarts, today after 5 s. This will be shortened to about 500 ms, and the PCB gets a separate watchdog chip.
* **Safety Limiter:** switches itself on after an error. After an unexpected ESP32 restart the car is automatically limited to a speed at which you can catch it, forward and reverse. It only switches off with a button while no pedal is pressed.
* **ESP32 test program:** checks the board and the firmware from the PC app. The app recommends it when the ESP32 crashes too often.
* **Battery cutoff (optional):** a relay or similar switch between the battery and the car's electronics, for the case that the ESC itself fails.
* **Phone temperature on the PC:** always visible in the finished app (today only a heat level in the video window).
* **Phone fan:** a fan header on the PCB, with the speed following the phone's temperature.
* **GPS position and speed:** the phone sends both to the PC, with the car on a map.
* **Connection display:** signal strength, delay and technology (Wi-Fi, 4G, 5G) of every link.
* **HUD widgets:** map, reception, pedals, speed and more, each can be switched on and off.
* **Speed Modes:** a simple speed limiter, for example when someone with less driving experience takes the controls. Set up 1 to 10 Speed Modes and choose how much power each one has. If you want no limit, use one with 100 %. They can't be changed while driving, so the car can't shoot off because the pedal is still pressed. A button for changing them is optional, and the setup wizard warns you to pick one you can't press by accident. You choose them yourself, they have nothing to do with the Safety Limiter.
* **Gearbox Mode (virtual gearbox and engine):** the alternative to Speed Modes. Shifting like in a real car, with clutch, stalling, overrev and gear grinding damage, and several gearbox types (manual, DCT, CVT, AMT). With gauges for RPM, speed and clutch, engine messages, and a generated engine sound so you can shift by ear. It may only reduce the throttle, never add any, and never affects the brake.
* **Soundboard:** search for a sound, mark it as a favorite, map it to a button, and play it through the phone's speaker. Optional: the setup wizard asks whether you want it, whether to search online or use your own sound files, and whether those are in the sound folder inside the program folder or in another folder you choose.

## Repo layout

```
/firmware      PlatformIO project: classic ESP32 (esp32dev) + ESP32-S3 (esp32s3)
/android       Android Studio project (Kotlin, minSdk 26)
/rig           C# / .NET rig program for Windows (Phase 2), see rig/README.md
/protocol      PROTOCOL.md: every message format, the single source of truth
/profiles      JSON car profiles (default.json + field reference)
/docs          wiring, test procedures, latency measurements
/tools         phone_net_check.py: checks the phone's network failsafe from the PC
```

## Phase 1: what you need

- ESP32 board: classic DevKit (WROOM-32, CP210x or CH34x USB chip) or an ESP32-S3 board with native USB.
- Android phone with USB OTG, Android 8 or newer, a USB-C OTG adapter (USB-C plug to USB-A socket) and a USB **data** cable for the board.
- RC car with a standard steering servo and a separate ESC with a 3-wire servo plug (forward / brake mode).
- [PlatformIO](https://platformio.org/install) on the PC to flash the firmware.
- Power, two options (details in [`docs/wiring.md`](docs/wiring.md)):
  - **A: phone power** (simplest): the phone powers the ESP32 through the USB cable. Nothing extra needed. If the cable is pulled, only the ESC's own signal-loss behavior stops the motor, so test T6 must pass for every ESC.
  - **B: car power**: a small **5 V UBEC** from the car battery powers the ESP32 and a **USB power blocker** keeps the phone's 5 V out. The ESP32 then keeps running when the cable is pulled, and its watchdog sets neutral.
- Wiring: see [`docs/wiring.md`](docs/wiring.md). **Read the power section first.**

## Phase 2: what you need in addition

- A Windows 10 / 11 PC with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). With winget: `winget install Microsoft.DotNet.SDK.10` (asks for admin rights once). The .NET *runtime* alone is not enough to build the rig program; `dotnet --list-sdks` must show a 10.x entry.
- Python 3.8 or newer for `tools/phone_net_check.py` (standard library only).
- A wheel and pedals that Windows sees as a game controller.
- PC and phone in the same network, Wi-Fi on 5 GHz recommended.

## Phase 3: what you need in addition

- A phone camera. 60 fps is used if the camera offers it to apps, otherwise the fastest rate it has.
- Windows with Media Foundation (part of every normal Windows 10 / 11). Windows **N** editions need the "Media Feature Pack" (Settings > Optional features).
- A network you trust: the video is sent only to the PC that controls the car, but it is **not encrypted** yet (planned for Phase 6).

## Build and flash the firmware

Install [PlatformIO](https://platformio.org/install) (VS Code extension or `pip install platformio`), then:

```
cd firmware
pio run -e esp32dev -t upload
```

- `pio run` compiles. `-e esp32dev` picks the classic ESP32 build (use `-e esp32s3` for an S3). `-t upload` flashes it over USB.
- The first build downloads the ESP32 toolchain (several hundred MB).
- Pins and baud rate are in `firmware/platformio.ini`. Everything else comes from the profile.

Unit tests of the firmware logic run on the PC (needs `gcc`/`g++`, on Windows for example via MSYS2):

```
pio test -e native
```

## Build and install the app

Open the `android` folder in Android Studio and press Run. Or from a terminal (with `JAVA_HOME` pointing to a JDK 17 or newer, for example Android Studio's `jbr` folder):

```
cd android
./gradlew installDebug
```

- `gradlew` is the Gradle wrapper: it downloads the right Gradle version by itself.
- `installDebug` builds a debug APK and installs it on the phone connected via USB debugging.
- `./gradlew testDebugUnitTest` runs the unit tests (protocols, network watchdog, throttle latch) on the PC.
- The app targets Android 16 (API 36). Targeting API 37 or newer would also need the `ACCESS_LOCAL_NETWORK` permission for the UDP link.

**Network drives:** if the project lives on a network share that belongs to another computer's user account, Gradle may fail with "can't be written to", and git may report "dubious ownership". Work from a local folder (or fix the share's owner / permissions).

## Build and run the rig program

```
dotnet run --project rig/RcSimBridge.Rig -- axes
dotnet run --project rig/RcSimBridge.Rig -- run
dotnet run --project rig/RcSimBridge.Rig -- run --video
```

Commands, input mapping and the live statistics: [`rig/README.md`](rig/README.md).

## Test

1. [`docs/test-procedure-phase1.md`](docs/test-procedure-phase1.md) proves the ESP32 watchdog and the app's USB safety behavior, and measures USB latency.
2. [`docs/test-procedure-phase2.md`](docs/test-procedure-phase2.md) proves the phone's network watchdog and throttle latch, and measures the Wi-Fi link.
3. [`docs/test-procedure-phase3.md`](docs/test-procedure-phase3.md) checks the video and measures its delay from light to screen.
4. [`docs/test-procedure-phase4.md`](docs/test-procedure-phase4.md) checks the motion data and the output to SimHub.

## Configuration

One JSON profile per car in `/profiles`. Field reference: [`profiles/README.md`](profiles/README.md). Message formats: [`protocol/PROTOCOL.md`](protocol/PROTOCOL.md).

## Dependencies and licenses

This project is MIT licensed. Every dependency was checked for compatibility (2026-12-10, video packages 2026-12-12). The NuGet licenses were read from each package's metadata, SDL3's from its LICENSE.txt.

| Dependency | Version | Used in | License | Note |
|---|---|---|---|---|
| [usb-serial-for-android](https://github.com/mik3y/usb-serial-for-android) | 3.12.0 | Android app | MIT | |
| Kotlin standard library | bundled with AGP | Android app | Apache 2.0 | |
| Android Gradle Plugin, Gradle wrapper | 9.1.0, 9.3.1 | Android build | Apache 2.0 | build tools, not shipped in the app |
| JUnit | 4.13.2 | Android unit tests | EPL 1.0 | tests only, not shipped |
| [arduino-esp32](https://github.com/espressif/arduino-esp32) | platform espressif32 9.0.0 | firmware | LGPL 2.1 | compiled into the firmware binary, see below |
| ESP-IDF (inside arduino-esp32) | | firmware | Apache 2.0 | |
| PlatformIO Core | 6.x | firmware build | Apache 2.0 | build tool, not shipped |
| Unity test framework | 2.6.1 | firmware unit tests | MIT | tests only |
| [ppy.SDL3-CS](https://github.com/ppy/SDL3-CS) | 2026.1002.1 | rig program | MIT | C# bindings for SDL3 |
| [SDL3](https://github.com/libsdl-org/SDL) | bundled in ppy.SDL3-CS | rig program | zlib | native `SDL3.dll`, joystick input |
| [Zeroconf](https://github.com/novotnyllc/Zeroconf) | 3.7.16 | rig program | MIT | mDNS discovery |
| System.Reactive | 5.0.0 | rig program | MIT | pulled in by Zeroconf |
| [Vortice.MediaFoundation](https://github.com/amerkoleci/Vortice.Windows) | 3.8.3 | rig program | MIT | C# bindings for the Windows video decoder |
| Vortice.DirectX, Vortice.Mathematics | 3.8.3, 2.1.0 | rig program | MIT | pulled in by Vortice.MediaFoundation |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta | rig program | MIT | pulled in by Vortice.MediaFoundation |
| .NET runtime and SDK | 10 | rig program | MIT | |
| xUnit, xunit.runner.visualstudio | 2.9.3, 3.1.4 | rig unit tests | Apache 2.0 | tests only |
| Microsoft.NET.Test.Sdk | 17.14.1 | rig unit tests | MIT | tests only |

**LGPL note (my reading, not legal advice):** the LGPL does not affect the license of this project's source code. If someone distributes a compiled firmware binary, the LGPL asks that users can rebuild it with a modified arduino-esp32. Publishing the full source (this repo) with build instructions covers that.

**H.264 note (my reading, not legal advice):** the video uses the H.264 encoder of the phone and the decoder of Windows. This project ships no codec of its own.

## License

MIT, see [LICENSE](LICENSE).
