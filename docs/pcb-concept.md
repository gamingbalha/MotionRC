# MotionRC PCB: concept

> **Idea, not a design.** State 2026-12-18, written by AI (Claude), not reviewed by an engineer. Nothing here is built or tested.

Wanted: one board on the car with 8 servo outputs, 8 LED outputs, a USB C port to the phone (data, charging with PPS, and flashing the ESP32), 2 USB ports for cameras, and an ESP32 module soldered on.

**Summary**
* Feasible, but the hard part is the phone port: the board must **charge the phone while the phone stays USB host**. That needs a USB PD data role swap, and not every phone or chip does it.
* Step 1 is a test with bought parts, before anything is designed.
* Several wishes conflict with each other or with physics (see "Conflicts"), each needs a decision.

## Step 1: prove the idea with bought parts (about 30 EUR, about 1 hour, estimate)

1. Buy a USB C hub with **PD pass through** (charger input on the hub, phone on the hub's USB C cable).
2. Plug in a USB C PD charger with PPS, the ESP32 DevKit and one USB (UVC) camera.
3. Connect the hub to the phone and start the app.
4. Check: the phone shows "charging" (ideally "Super fast charging") **and** the app still sees the ESP32.
5. Optional: check that a UVC camera app on the phone shows the camera.

If 4 fails, the phone does not accept being host while it is charged, and no PCB should be built around that. Many hub chips also cannot do it (TI and ST forum answers, user reports, not specs).

## Block diagram

```
Car battery (2S..4S) ── fuse ── reverse polarity protection
     │
     ├─ buck 5 V 3 A ──── hub, cameras, ESP32 (3.3 V LDO)
     │
     └─ buck boost (PPS) ── USB C to phone (VBUS)
                                │ CC lines
                          USB PD controller (source + DR_Swap to UFP)
                                │ D+/D-
                          USB 2.0 hub (4 ports)
                           ├─ ESP32-S3 (native USB)
                           ├─ camera 1
                           └─ camera 2

ESP32-S3 ── 8 servo outputs (3 pin headers, power from the ESC BEC)
         ├─ fan (PWM, tach)
         └─ I2C ── PCA9685 ── 8 LED outputs (N MOSFET low side switches), 8 spare
```

## Parts (candidates, datasheets still to read in full)

| Block | Candidate | Why | Source quality |
|---|---|---|---|
| Microcontroller | ESP32-WROOM-32E (plus CP2102N) or ESP32-S3-WROOM-1, module soldered flat | native USB (no USB serial chip), certified radio, flash included | Espressif docs |
| USB PD controller | TI TPS25751 | PD 3.1, PPS source, can be set to UFP and do DR_Swap, controls a TI buck boost | TI docs and TI forum |
| PPS power stage | TI TPS55288 buck boost (with TPS25751), or Infineon CCG7S (PD controller and buck boost in one chip, 4 to 24 V in, 3.3 to 21.5 V out, PPS) | battery voltage can be above or below the phone voltage | TI page; CCG7S from datasheet snippets only, DR_Swap not checked |
| USB hub | Microchip USB2514B (USB 2.0, 4 ports) | in production, 3.3 V, common | Microchip product page |
| LED outputs | NXP PCA9685 (16 PWM outputs over I2C) plus 8 small N MOSFETs (logic level, for example AO3400A class) for brighter LEDs | 2 ESP32 pins instead of 8 | NXP product page; MOSFETs: inference |
| Servo outputs | 8 standard 3 pin headers, optional 74AHCT125 level shifter to 5 V | some servos and ESCs dislike 3.3 V signals | inference |
| 5 V supply | synchronous buck, 6 to 17 V in, 5 V 3 A out | hub, ESP32, two cameras | inference, part to choose |
| Protection | fuse, reverse polarity MOSFET, TVS on the battery input | car batteries deliver huge currents | general practice |

## Charge switch (decided 2026-12-15)

The board must work with every phone, also one that refuses the role swap. A switch selects the mode:

| Switch | CC lines | VBUS | Phone is | Charging | Talks to ESP32 and cameras |
|---|---|---|---|---|---|
| **Charge** | PD controller (source, then DR_Swap) | from the board | host after the swap | yes, if the phone accepts the swap | yes, if the swap works |
| **No charge** | fixed 5.1 kΩ to ground on CC1 and CC2 (the board looks like a normal USB device) | board output cut off, the board only senses it | host from the start | no, the battery drains | yes, always |

Notes:
* The switch must change the **CC lines** (and cut the board's VBUS output). Only turning off PD is not enough: a board that still offers power stays host (inference from the USB C role rules).
* In "No charge" mode the hub, ESP32 and cameras still run from the car battery, never from the phone's VBUS (inference: phone OTG power is limited, to check).
* "No charge" mode also solves flashing: a PC is a power source, the board is then a normal device, so the PC can flash the ESP32.
* Docs get a list of phones with the result of the hub test (charges and talks: yes / no).
* Charge mode is the default only after it worked once with that phone.

## ESP32 choice (decided: module soldered flat)

The planned module is the **ESP32-WROOM-32E** (classic ESP32, same chip as the DevKit). Compared with the ESP32-S3-WROOM-1:

| | ESP32-WROOM-32E | ESP32-S3-WROOM-1 |
|---|---|---|
| USB | none on the chip (to confirm in the datasheet), needs a USB serial chip (CP2102N or CH340) | native USB, no extra chip |
| PWM channels (LEDC) | **16**: 8 servos and 8 LEDs without tricks | 8, LEDs need MCPWM |
| Firmware | the current `esp32dev` build, tested | `esp32s3` build exists, never tested on hardware |

The radio is not used (the ESP32 only talks USB), so the PCB antenna only needs its keep out area. Both are fine, the 32E is the less risky choice for the firmware.

## Universal use (added 2026-12-18)

The board should also suit other ESP32 projects, and take a normal RC receiver.

* **Receiver input:** 3 pin headers for receiver channels into ESP32 input pins, plus one serial receiver input (SBUS, CRSF, iBUS: all channels on one pin). On the classic ESP32, GPIO 34 to 39 are input only and suit this (to confirm in the datasheet).
* **Selector "Receiver / ESP32 / Both":** a hardware 2 to 1 selector per output (for example a 74LVC157 class chip). If the ESP32 stops or resets, the selector falls back to the receiver (inference, to design). "Both" (hybrid) means: the receiver's signals go into the ESP32, which passes them through unchanged or changes them first (traction control, gyro, limits) before it outputs them.
* **Pin budget:** 8 servo outputs, 8 LEDs, receiver inputs and USB do not all fit on the module's free pins. The LEDs therefore move to a PCA9685, see "Who drives which output" (still to count).
* **Headers for other projects:** spare GPIO, I2C, UART, 3.3 V and 5 V.
* **Optional IMU on the board** (6 axis, I2C): lets the ESP32 run a steering gyro locally (brief idea 8.13).

## Who drives which output (decided 2026-12-18)

| Job | Driven by | Why |
|---|---|---|
| 8 servo and ESC outputs | ESP32 directly (LEDC) | the pulses stop when the ESP32 resets, finer steps |
| 8 LEDs | PCA9685 over I2C, at a few hundred Hz | 2 pins instead of 8, 8 outputs spare |
| Fan | ESP32 directly (LEDC) | needs about 25 kHz |

**Never put an ESC or the steering on the PCA9685 without an extra failsafe.** The chip makes its pulses on its own and can keep sending the last throttle value when the ESP32 hangs. A Linux kernel patch describes outputs that are still active after a reset of the main processor. Its OE pin can switch all outputs off, but a hung ESP32 cannot be trusted to do that, so it would need a separate hardware watchdog.

Other limits: one frequency for all 16 outputs (servos at 50 Hz and dimmed LEDs do not mix), and steps of about 4.9 µs at 50 Hz (20000 / 4096). For other projects without a runaway risk, the chip can drive servos.

To check in the full datasheet before drawing the board: OE pin and behavior after an ESP32 reset.

## Watchdog chip (decided 2026-12-18)

A small separate chip restarts the ESP32 when its firmware hangs. It replaces the idea of a second ESP32: it has no software that can crash.

* **How it works:** the motor control loop toggles one ESP32 pin. If the toggling stops, or comes too fast (window watchdog), the chip pulls the ESP32's reset pin (EN). The pulses stop, and the ESC's own reaction to a lost signal stops the motor.
* **Candidate:** TI TPS3430, a window watchdog with adjustable times. Datasheet still to read in full.
* **Feed it only from the control loop**, after the outputs were written. Never from a separate task or a timer, because those can keep running while the control loop hangs.
* **Pull down resistors** on the servo and ESC signals, so the lines stay low during a reset (inference, to check).
* **Flashing and booting:** the chip must not fire while the ESP32 is flashed or starts up. Needs a jumper or an enable signal.
* **The reset reason gets lost:** the classic ESP32 does not report a reset through its pin as such (Espressif docs). The phone therefore has to notice the restart itself.
* **A dead watchdog chip says nothing.** The ESP32 test program must check it by stopping the toggling on purpose.

This comes after the shorter internal watchdog in the firmware, it does not replace it.

## Battery cutoff (optional, added 2026-12-18)

For the case that the ESC itself fails at full throttle. A relay between the battery and everything else, controlled by the ESP32.

* **Wish:** an option or a separate PCB variant, because connectors and currents differ from car to car.
* **Suggestion (AI, not decided):** no second PCB. The normal board only gets a small control output, and the user adds a switch that fits the car's battery and current.
* **Must open by itself:** the switch stays closed only while the ESP32 **and** the watchdog chip are fine. Without a signal it opens.
* **Contacts can weld shut:** ESCs have large capacitors, and switching on such a load causes a current spike that can weld relay contacts (Omron and Panasonic warn about this). It needs a precharge circuit or a suitable electronic switch, and real tests.
* **Steering is lost too** if everything is cut. Better to cut only the ESC and feed the servo and the board separately (inference, depends on the car).
* **When to open:** when the motor keeps running without a signal. The ESP32 cannot see that by itself, it needs a wheel speed or current sensor, or the emergency stop button.

## Phone fan (added 2026-12-18)

A header for a fan that cools the phone. The phone sends its wanted fan speed to the ESP32 over USB.

* **Header:** 4 pins (ground, 5 V, tach, PWM). 5 V comes from the board's own supply, so it does not depend on the battery type. Use a 5 V fan, not a 12 V PC fan.
* **PWM:** 25 kHz (21 to 28 kHz allowed), open drain output through a small transistor, because the fan may pull the line up to 5 V. The tach line gives 2 pulses per turn and needs a pull up to 3.3 V.
* **Simple 2 wire fans:** an additional MOSFET that switches the 5 V line would support them too (to decide).
* **Failsafe:** full speed when the phone link is lost.
* **PWM channels:** the LEDs run on the PCA9685, so the ESP32 has free LEDC channels for the fan. The PCA9685 cannot drive the fan itself, it stops at 1526 Hz.
* **Vibration:** do not fix the fan rigidly to the phone, its motion sensor feeds the rig (inference, to measure).

## Conflicts in the requirements

1. **Flashing over the phone port** (solved by the charge switch, see above). A PC port is also a power source. Two sources on one USB C port do not connect unless the board's port is dual role. Options: make the PD controller dual role, add pads or a tiny second port for flashing, or flash updates through the phone app later.
2. **"Every phone at full power."** PPS covers Samsung (Super Fast Charging uses PD 3.0 PPS) and Pixel. Brands with their own schemes (for example OnePlus VOOC, Xiaomi) only get standard PD speed.
3. **45 W from the car battery.** About 6 A extra from a 2S pack, a 5 A e marked cable, and heat on the car next to a phone that already runs hot from camera and encoder. **25 W** is the realistic target (inference).
4. **"Cameras directly on the board."** Phone style camera modules (MIPI) cannot reach the phone. Only USB (UVC) camera modules work, and whether Android supports them depends on the phone (known risk in the brief).
5. **"Bare ESP32."** A bare chip needs your own RF layout, crystal, flash and antenna, and loses the module's radio certification. A module soldered flat also meets "no socket, no header".
6. **16 outputs** (solved): servos on the ESP32, LEDs on the PCA9685, see "Who drives which output".

## Options

| Option | Upside | Downside |
|---|---|---|
| A: bought PD hub + simple own board (ESP32-S3, outputs, power) | quick, cheap, low risk | more cables and parts on the car |
| B: full board as in the requirements | one clean board | hardest: PD, buck boost, 4 layers likely, a lot of debugging |
| C: own board with PD at fixed 5 V (no PPS, no buck boost) | simpler power stage | still needs the PD chip for the role swap; charges with at most 15 W (5 V, 3 A) |
| (not an option) plain 5 V without any PD chip | | the board becomes USB host, the phone no longer talks to the ESP32 |

Current pick: **step 1 test, then A**, and B only once A runs.

## Sources
* TI TPS25751: https://www.ti.com/product/TPS25751A , datasheet https://ti.com/lit/pdf/SLVSH93 , UFP and DR_Swap: https://ti.com/document-viewer/lit/html/SLVUCR8A/GUID-9FDDF5B4-6D82-46E0-9177-FC0D827C0A5D and https://e2e.ti.com/support/power-management-group/power-management/f/power-management-forum/1564925/tps25751-tps25751s-power-data-role-specification-and-settings
* Infineon CCG7S: https://www.infineon.com/assets/row/public/documents/30/49/infineon-ez-pd-ccg7s-automotive-single-port-usb-type-c-with-pd-and-buck-boost-controller-datasheet-en.pdf
* Microchip USB2514B: https://microchip.com/en-us/product/usb2514b
* ESP32-S3 LEDC (8 channels): https://docs.espressif.com/projects/esp-idf/en/v5.0/esp32s3/api-reference/peripherals/ledc.html , MCPWM: https://docs.espressif.com/projects/esp-idf/en/v4.4.2/esp32s3/api-reference/peripherals/mcpwm.html
* Role swap and hubs (forum, user reports): https://ti.com/document-viewer/lit/html/SLYY109B/GUID-DC703803-64D6-4C4A-8277-9153A58D8566 , https://community.st.com/power-management-53/stusb4700qtr-powersource-and-datasink-142138 , https://e2e.ti.com/support/interface-group/interface/f/interface-forum/896116/tusb4041i-how-to-get-a-usb-c-device-be-in-upstream-host-mode-and-also-be-charged-simultaneously
* NXP PCA9685: https://www.nxp.com/products/pca9685 , outputs still active after a reset: https://lore.kernel.org/patchwork/patch/1354151/
* Watchdog chip: https://www.ti.com/product/TPS3430 , ESP32 reset reasons: https://docs.espressif.com/projects/esp-idf/en/latest/esp32/api-reference/system/misc_system_api.html
* Relay contacts and capacitive loads: https://www.ia.omron.com/product/cautions/36/safety_precautions.html , https://industry.panasonic.com/global/en/products/control/relay/cautions_use
* Fan PWM: https://noctua.at/pub/media/wysiwyg/Noctua_PWM_specifications_white_paper.pdf
* Samsung 45 W charger (PD 3.0 PPS): https://www.samsung.com/us/business/mobile-accessories/45w-pd-power-adapter-with-5a-usb-c-cable-black-sku-ep-t4511xbegus/
