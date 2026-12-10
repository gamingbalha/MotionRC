# RC Sim Bridge

Drive a real RC car from a motion sim rig. An Android phone on the car is the "brain", a Windows PC at the rig runs the control program, and a motion platform moves like the car via SimHub.

> **Safety first.** An RC car at full throttle can hurt people and break things. Test with the **wheels off the ground** until every failsafe test in `docs/` passes. The default profile limits throttle to 30 %.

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

## Status

| Phase | Content | State |
|---|---|---|
| 1 | ESP32 firmware + USB link, Android app skeleton, watchdog tests | **built, waiting for hardware tests** |
| 2 | Rig program (C#), SDL input, profiles, UDP control, mDNS, phone network watchdog | not started |
| 3 | Low-latency video phone to PC | not started |
| 4 | IMU to SimHub, filtering, video / motion sync | not started |
| 5 | Display modes (16:9, 48:9, VR) | not started |
| 6 | Remote networking (Tailscale) | not started |

## Repo layout

```
/firmware      PlatformIO project: classic ESP32 (esp32dev) + ESP32-S3 (esp32s3)
/android       Android Studio project (Kotlin, minSdk 26)
/rig           C# / .NET rig program (Phase 2)
/protocol      PROTOCOL.md: every message format, the single source of truth
/profiles      JSON car profiles (default.json + field reference)
/docs          wiring, test procedures, latency measurements
```

## Phase 1: what you need

- ESP32 board: classic DevKit (WROOM-32, CP210x or CH34x USB chip) or an ESP32-S3 board with native USB.
- Android phone with USB OTG, Android 8 or newer, plus a matching OTG cable.
- RC car with a standard steering servo and an ESC (forward / brake mode).
- A small **5 V UBEC** (regulator from the car battery) to power the ESP32, so it keeps running and holds neutral when the USB cable is pulled.
- A **USB power blocker** (passes data, blocks 5 V), so the phone and the car never both power the ESP32.
- Wiring: see [`docs/wiring.md`](docs/wiring.md). **Read the power section first.**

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
- `./gradlew testDebugUnitTest` runs the protocol unit tests on the PC.

**Network drives:** if the project lives on a network share that belongs to another computer's user account, Gradle may fail with "can't be written to", and git may report "dubious ownership". Work from a local folder (or fix the share's owner / permissions).

## Test

Follow [`docs/test-procedure-phase1.md`](docs/test-procedure-phase1.md). It proves the ESP32 watchdog and the app's safety behavior, and measures USB latency.

## Configuration

One JSON profile per car in `/profiles`. Field reference: [`profiles/README.md`](profiles/README.md). Message formats: [`protocol/PROTOCOL.md`](protocol/PROTOCOL.md).

## Dependencies and licenses

This project is MIT licensed. Every dependency was checked for compatibility (2026-12-10).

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

**LGPL note (my reading, not legal advice):** the LGPL does not affect the license of this project's source code. If someone distributes a compiled firmware binary, the LGPL asks that users can rebuild it with a modified arduino-esp32. Publishing the full source (this repo) with build instructions covers that.

## License

MIT, see [LICENSE](LICENSE).
