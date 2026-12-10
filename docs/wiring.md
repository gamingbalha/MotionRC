# Wiring (Phase 1)

```
 Phone (USB-C, OTG host)
   |
   | USB OTG cable (USB-C to micro-USB or USB-C, depending on the board)
   v
 ESP32 board
   GPIO steering ------------------> steering servo signal (white / yellow)
   GPIO ESC -----------------------> ESC signal (white / yellow)
   GND ----------------------------> ESC / servo GND (black / brown)   COMMON GROUND, mandatory

 Car battery --> ESC --> motor
 ESC BEC +5 V (red) --> steering servo + only
```

**Motor power never goes through the phone.** The servo is powered by the ESC's BEC (or a separate BEC), not by the ESP32 or the phone.

## Pins

Defaults, set per board in `firmware/platformio.ini` (`PIN_STEER`, `PIN_ESC`). Change them there if your board needs other pins.

| Board (PlatformIO env) | Steering | ESC | Pins to avoid |
|---|---|---|---|
| Classic ESP32 DevKit, WROOM-32 (`esp32dev`) | GPIO 25 | GPIO 26 | 0, 2, 5, 12, 15 (strapping), 1 / 3 (USB-UART), 6-11 (flash), 34-39 (input only), 14 (pulses at boot) |
| ESP32-S3 (`esp32s3`) | GPIO 4 | GPIO 5 | 0, 3, 45, 46 (strapping), 19 / 20 (native USB), 26-32 (flash), 33-37 (PSRAM on octal-PSRAM modules) |

Sources: strapping and flash pins are from Espressif's datasheets. The "pulses at boot" pins of the classic ESP32 (1, 3, 5, 14, 15) come from community testing (Random Nerd Tutorials pinout guide), not from an Espressif table. The S3 PSRAM range depends on the module; I did not verify it against your exact board.

## ESP32-S3: which USB port

Many S3 boards have two USB ports. The firmware uses the **native USB port** (Espressif VID 0x303A), usually labeled "USB". The other one (labeled "UART" or "COM") goes through a USB-UART chip. Check the silkscreen of your board.

## Signal level (3.3 V)

The ESP32 outputs 3.3 V pulses. Most servos and ESCs accept that. If a servo jitters or an ESC does not arm, it may need 5 V logic: add a level shifter (for example a 74AHCT125 powered from the BEC 5 V). This is general experience, not a spec: check your servo / ESC documentation.

## Power: you have to choose (open decision)

Espressif's DevKitC guide says the board must be powered by **"one and only one"** of USB, the 5V pin or the 3V3 pin, otherwise the board or the power source can be damaged ([ESP32-DevKitC user guide](https://docs.espressif.com/projects/esp-dev-kits/en/latest/esp32/esp32-devkitc/user_guide.html), "Power Supply Options").

| | A: ESP32 powered by the phone (default for Phase 1) | B: ESP32 powered by the car |
|---|---|---|
| Wiring | USB cable only. BEC red wire **not** connected to the ESP32. | BEC 5 V to the 5V pin **and** a USB cable or adapter with VBUS cut ("USB power blocker") |
| USB unplugged | ESP32 turns off, pins carry no pulses. **The ESC's own signal-loss failsafe decides** (most car ESCs stop the motor, verify yours: test T6). | ESP32 keeps running and outputs neutral within `esp32_watchdog_ms`. |
| Extra parts | none | USB power blocker |
| Phone battery | feeds the ESP32 (roughly 50-100 mA, my estimate) | not used |

**Never connect the BEC 5 V to the ESP32 while the phone also powers it over USB.** The two 5 V supplies would fight, and current can flow back into the phone.

## ESC setup

- Program the ESC to **forward / brake (no reverse)** with its programming card, jumper or button procedure. In a reverse-capable mode the brake pedal can engage reverse.
- Many ESCs learn their throttle range (neutral / full forward / full brake). Do that once with a normal RC transmitter set to 1000 / 1500 / 2000 µs, or adjust the `throttle` values in the profile to match the ESC.
- Most ESCs only arm when they see a steady neutral signal. The firmware sends neutral for `esc_arm_ms` (default 2 s) after it receives the config.

## DTR / RTS and the auto-reset circuit (classic DevKits)

Classic DevKits connect the USB-UART chip's DTR and RTS lines to the ESP32's EN (reset) and IO0 (boot mode) pins, so a PC can flash without pressing buttons. The logic, from esptool's reset sequence:

| DTR | RTS | Effect |
|---|---|---|
| off | off | normal run |
| on | on | normal run |
| off | on | **EN low = reset** |
| on | off | IO0 low (only matters during a reset) |

Some drivers switch both lines on when the port opens. If the app then turned DTR off first, the board would pass through "DTR off, RTS on" and reset. The app therefore clears **RTS first, then DTR** (`UsbLink.kt`).

**How to verify:** the hello line shows the ESP32 uptime. Press Disconnect, wait 10 s, press Connect. The uptime must keep growing. If it restarts near 0 every time, opening the port resets your board (see test T2).

## USB OTG notes

- The phone must support USB OTG (host mode). Most current Android phones do.
- Charging the phone while it runs USB OTG depends on the phone. A powered USB-C OTG hub may work, but this is device-dependent and not tested here.
