# MotionRC PCB: concept

> **Idea, not a design.** State 2026-12-15, written by AI (Claude), not reviewed by an engineer. Nothing here is built or tested.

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
         └─ 8 LED outputs (N MOSFET low side switches)
```

## Parts (candidates, datasheets still to read in full)

| Block | Candidate | Why | Source quality |
|---|---|---|---|
| Microcontroller | ESP32-WROOM-32E (plus CP2102N) or ESP32-S3-WROOM-1, module soldered flat | native USB (no USB serial chip), certified radio, flash included | Espressif docs |
| USB PD controller | TI TPS25751 | PD 3.1, PPS source, can be set to UFP and do DR_Swap, controls a TI buck boost | TI docs and TI forum |
| PPS power stage | TI TPS55288 buck boost (with TPS25751), or Infineon CCG7S (PD controller and buck boost in one chip, 4 to 24 V in, 3.3 to 21.5 V out, PPS) | battery voltage can be above or below the phone voltage | TI page; CCG7S from datasheet snippets only, DR_Swap not checked |
| USB hub | Microchip USB2514B (USB 2.0, 4 ports) | in production, 3.3 V, common | Microchip product page |
| LED switches | 8 small N MOSFETs (logic level, for example AO3400A class) | ESP32 pins give only a few mA | inference |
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
* **Pin budget:** 8 servo outputs, 8 LEDs, receiver inputs and USB do not all fit on the module's free pins. An I2C LED driver or I/O expander frees pins (inference, to count).
* **Headers for other projects:** spare GPIO, I2C, UART, 3.3 V and 5 V.
* **Optional IMU on the board** (6 axis, I2C): lets the ESP32 run a steering gyro locally (brief idea 8.13).

## Phone fan (added 2026-12-18)

A header for a fan that cools the phone. The phone sends its wanted fan speed to the ESP32 over USB.

* **Header:** 4 pins (ground, 5 V, tach, PWM). 5 V comes from the board's own supply, so it does not depend on the battery type. Use a 5 V fan, not a 12 V PC fan.
* **PWM:** 25 kHz (21 to 28 kHz allowed), open drain output through a small transistor, because the fan may pull the line up to 5 V. The tach line gives 2 pulses per turn and needs a pull up to 3.3 V.
* **Simple 2 wire fans:** an additional MOSFET that switches the 5 V line would support them too (to decide).
* **Failsafe:** full speed when the phone link is lost.
* **PWM channels:** 8 servos and 8 LEDs already use all 16 LEDC channels of the ESP32-WROOM-32E. The fan needs a 17th: use MCPWM, or move the LEDs to an I2C LED driver, which also solves the pin budget above.
* **Vibration:** do not fix the fan rigidly to the phone, its motion sensor feeds the rig (inference, to measure).

## Conflicts in the requirements

1. **Flashing over the phone port** (solved by the charge switch, see above). A PC port is also a power source. Two sources on one USB C port do not connect unless the board's port is dual role. Options: make the PD controller dual role, add pads or a tiny second port for flashing, or flash updates through the phone app later.
2. **"Every phone at full power."** PPS covers Samsung (Super Fast Charging uses PD 3.0 PPS) and Pixel. Brands with their own schemes (for example OnePlus VOOC, Xiaomi) only get standard PD speed.
3. **45 W from the car battery.** About 6 A extra from a 2S pack, a 5 A e marked cable, and heat on the car next to a phone that already runs hot from camera and encoder. **25 W** is the realistic target (inference).
4. **"Cameras directly on the board."** Phone style camera modules (MIPI) cannot reach the phone. Only USB (UVC) camera modules work, and whether Android supports them depends on the phone (known risk in the brief).
5. **"Bare ESP32."** A bare chip needs your own RF layout, crystal, flash and antenna, and loses the module's radio certification. A module soldered flat also meets "no socket, no header".
6. **16 outputs** (no issue with the ESP32-WROOM-32E). The ESP32-S3's LEDC has 8 channels, used by the servos. The LEDs then use MCPWM (2 units with 3 output pairs each) or plain on/off pins. The firmware needs an S3 version of its PWM setup.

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
* Samsung 45 W charger (PD 3.0 PPS): https://www.samsung.com/us/business/mobile-accessories/45w-pd-power-adapter-with-5a-usb-c-cable-black-sku-ep-t4511xbegus/
