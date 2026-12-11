# Wiring (Phase 1)

There are two ways to power the ESP32. **Read "Power" below before you wire anything.**

- **A: phone power** (simplest, used for the first prototypes). The phone powers the ESP32 through the USB cable. Nothing extra to buy.
- **B: car power** (for later, or for an ESC that fails test T6). A small 5 V UBEC from the car battery powers the ESP32, and a USB power blocker keeps the phone's 5 V out.

## Option A: ESP32 powered by the phone

```
 Phone (USB-C, OTG host)
   |
   | USB-C OTG adapter (USB-C plug to USB-A socket)
   | USB data cable to the board (micro-USB or USB-C)
   v
 ESP32 board (gets its power through this cable)
   5V / VIN / 3V3 pins: NOTHING CONNECTED
   GPIO steering ------------------> steering servo signal (white / yellow)
   GPIO ESC -----------------------> ESC signal (white / yellow)
   GND ----------------------------> ESC / servo GND (black / brown)   COMMON GROUND, mandatory

 Car battery --> ESC --> motor
 ESC BEC + (red)   --> steering servo + (red) only, never to the ESP32
 ESC BEC - (black) --> steering servo - and ESP32 GND
```

Without a receiver, the ESC's and the servo's 3-wire plugs need a small adapter: a servo Y cable or a piece of pin header that joins the two red wires and the two black wires, with the two signal wires going to the ESP32.

## Option B: ESP32 powered by the car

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

**In both options, motor power never goes through the phone, and the servo is powered by the ESC's BEC.**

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

## Power

Espressif's DevKitC guide says the board must be powered by **"one and only one"** of USB, the 5V pin or the 3V3 pin, otherwise the board or the power source can be damaged ([ESP32-DevKitC user guide](https://docs.espressif.com/projects/esp-dev-kits/en/latest/esp32/esp32-devkitc/user_guide.html), "Power Supply Options"). Both options follow that rule in a different way.

### Option A: phone power

The phone's USB port powers the ESP32. So:

1. **Nothing from the car may reach the ESP32's 5V, VIN or 3V3 pins.** The ESC's red BEC wire goes to the servo only. If both the phone and the car fed the ESP32, the two supplies would fight and current could flow into the phone.
2. **The servo never runs from the ESP32's 5V pin.** A servo under load pulls current spikes far beyond what a phone's USB port is meant to deliver. The voltage dips would reset the ESP32 (the app then shows "Last reset: BROWNOUT") or make the phone switch the USB power off. (My inference from the USB power limits, not measured.)
3. **Use a data cable.** Many micro-USB cables only carry power. Symptom: the ESP32's LED is on, but the app says "No USB serial device found".
4. **Use the OTG adapter (USB-C plug to USB-A socket) and a normal USB cable.** A direct USB-C to USB-C cable may not work: some boards with a USB-C socket lack the resistors that tell the phone a device is connected, so the phone gives no power. (Community knowledge about cheap boards, not checked on your board.)

**What option A costs in safety.** When the cable is pulled or the phone shuts down (crash, empty battery), the ESP32 turns off and sends no pulses at all. The ESP32 watchdog cannot act then. **Only the ESC's own signal-loss behavior stops the motor.** Most ESCs stop when the pulses stop, but this is not guaranteed and the delay differs between ESCs (general experience, not a spec). **Test T6 checks this for each ESC. If an ESC keeps the motor running, that car needs option B.**

Everything else stays covered as before: if the app crashes, is killed or the phone freezes, the USB power stays on, the ESP32 keeps running and its watchdog sets neutral within `esp32_watchdog_ms` (250 ms). The phone's network watchdog (Phase 2) does not depend on the power option.

Battery: the phone cannot charge while it runs USB OTG through a plain adapter, and it also powers the ESP32. Start tests with a charged phone. The firmware never turns on the ESP32's own Wi-Fi, which keeps its current draw low.

### Option B: car power

The ESP32 is powered by the car, not by the phone. When the USB cable is pulled, the ESP32 keeps running and its watchdog sets throttle to neutral within `esp32_watchdog_ms` (250 ms). That is the advantage over option A: a pulled cable is handled by the ESP32 watchdog, not by the ESC.

1. **Block the phone's 5 V.** Put a USB power blocker (an adapter that passes the data lines but not 5 V) between the OTG adapter and the board's cable. Do-it-yourself alternatives: a USB-A cable with the red wire cut, or tape over the VBUS pin of a USB-A plug (a common 3D-printer trick, community knowledge). **Never connect car 5 V to the ESP32 without the blocker**: the two 5 V supplies would fight and current can flow into the phone.
2. **Feed 4.8 to 5.5 V into the 5V pin, not more.** On many DevKits the 5V pin is wired straight to the USB connector's VBUS, which the USB chip senses. Many ESC BECs output 6 V or more for the servo. Use a separate small **5 V UBEC** from the car battery, or the ESC's BEC only if a multimeter shows 4.8 to 5.5 V. (My inference from the 5 V USB spec and typical board layouts: check your board's schematic.)

**Why a separate UBEC and not the ESC's BEC:** a steering servo under load pulls current spikes from the BEC. If the ESP32 shares it, the voltage dips can reset the ESP32 (brownout). The app then shows "Last reset: BROWNOUT".

**To verify on your board:** with the phone's 5 V blocked, the USB chip must still be detected by the phone. On boards where the 5V pin and the USB connector's VBUS are the same wire, the chip sees the car's 5 V and works. Boards with a protection diode in that path may behave differently. Test T0 checks this.

## ESC setup

- Program the ESC to **forward / brake (no reverse)** with its programming card, jumper or button procedure. In a reverse-capable mode the brake pedal can engage reverse.
- Many ESCs learn their throttle range (neutral / full forward / full brake). Do that once with a normal RC transmitter set to 1000 / 1500 / 2000 µs, or adjust the `throttle` values in the profile to match the ESC.
- Most ESCs only arm when they see a steady neutral signal. The firmware sends neutral for `esc_arm_ms` (default 2 s) after it receives the config.
- The car needs a **separate ESC with a standard 3-wire servo plug**. Some cheap ready-to-run cars have the receiver and ESC on one board without a servo-style throttle input: those cannot be driven by the ESP32 without replacing the ESC.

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
- Charging the phone while it runs USB OTG depends on the phone. A powered USB-C OTG hub may work, but this is device-dependent and not tested here. With option A the hub would also power the ESP32.
