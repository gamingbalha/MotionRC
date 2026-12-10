# Wiring (Phase 1)

```
 Phone (USB-C, OTG host)
   |
   | USB-C OTG adapter
   | USB power blocker (data passes, 5 V blocked)
   | USB cable to the board (micro-USB or USB-C)
   v
 ESP32 board                             5 V UBEC (small separate regulator)
   5V pin <------------------------------ +5 V out
   GND <--------------------------------- GND out        UBEC input <-- car battery
   GPIO steering ------------------> steering servo signal (white / yellow)
   GPIO ESC -----------------------> ESC signal (white / yellow)
   GND ----------------------------> ESC / servo GND (black / brown)   COMMON GROUND, mandatory

 Car battery --> ESC --> motor
 ESC BEC (red) --> steering servo + only
```

**Motor power never goes through the phone.** The servo is powered by the ESC's BEC. The ESP32 is powered by the car (see "Power" below), never by the phone.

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

## Power: the ESP32 runs from the car

The ESP32 is powered by the car, not by the phone. When the USB cable is pulled, the ESP32 keeps running and its watchdog sets throttle to neutral within `esp32_watchdog_ms` (250 ms). That is what makes the watchdog trigger on USB disconnect.

Espressif's DevKitC guide says the board must be powered by **"one and only one"** of USB, the 5V pin or the 3V3 pin, otherwise the board or the power source can be damaged ([ESP32-DevKitC user guide](https://docs.espressif.com/projects/esp-dev-kits/en/latest/esp32/esp32-devkitc/user_guide.html), "Power Supply Options"). That gives two rules:

1. **Block the phone's 5 V.** Put a USB power blocker (an adapter that passes the data lines but not 5 V) between the OTG adapter and the board's cable. Do-it-yourself alternatives: a USB-A cable with the red wire cut, or tape over the VBUS pin of a USB-A plug (a common 3D-printer trick, community knowledge). **Never connect car 5 V to the ESP32 without the blocker**: the two 5 V supplies would fight and current can flow into the phone.
2. **Feed 4.8 to 5.5 V into the 5V pin, not more.** On many DevKits the 5V pin is wired straight to the USB connector's VBUS, which the USB chip senses. Many ESC BECs output 6 V or more for the servo. Use a separate small **5 V UBEC** from the car battery, or the ESC's BEC only if a multimeter shows 4.8 to 5.5 V. (My inference from the 5 V USB spec and typical board layouts: check your board's schematic.)

**Why a separate UBEC and not the ESC's BEC:** a steering servo under load pulls current spikes from the BEC. If the ESP32 shares it, the voltage dips can reset the ESP32 (brownout). The app then shows "Last reset: BROWNOUT".

**To verify on your board:** with the phone's 5 V blocked, the USB chip must still be detected by the phone. On boards where the 5V pin and the USB connector's VBUS are the same wire, the chip sees the car's 5 V and works. Boards with a protection diode in that path may behave differently. Test T0 checks this.

Not used: powering the ESP32 from the phone. On unplug the ESP32 would turn off, and only the ESC's own signal-loss behavior would stop the motor.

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
