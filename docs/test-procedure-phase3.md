# Phase 3 test procedure: video

Goal: see the phone's camera on the PC with low delay, **measure that delay**, and prove that video never disturbs the control link.

Do the Phase 2 procedure first.

## Setup

- App updated to the Phase 3 version, rig program built (`dotnet build rig`). The firmware did not change.
- PC and phone in the same Wi-Fi, 5 GHz. Best: PC on a network cable.
- **Windows N editions** (no media features): install the "Media Feature Pack" under Windows Settings > Optional features. Normal Windows editions need nothing.
- Windows firewall: allow the rig program for private networks if it asks.
- **V5 and V6 can spin the wheels: car on a stand.** The other tests need no car and no ESP32.
- Only use a network you trust: the video is **not encrypted** yet (planned for Phase 6).

## V1: logic unit tests (PC, no hardware)

```
cd android
./gradlew testDebugUnitTest
cd ..
dotnet test rig
```

Expected: Android 24 tests pass, rig 21 tests pass.

Already run during development. Run it again only after changing code. "Gradle requires JVM 17 or later": your terminal uses an old Java. Point it to Android Studio's Java, only for this PowerShell window:

```
$env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
```

If the project is on a network share, Gradle may still refuse to build: see "Network drives" in the main README.

## V2: first picture

1. App: turn on **Video to the PC (camera)** and allow the camera.
2. PC: `dotnet run --project rig/RcSimBridge.Rig -- run --video`

Expected: a second window shows the camera. Two lines at the top show size, frames per second, data rate, lost frames and the delay. Keys in the window: **S** hides the lines, **F** full screen, **Esc** closes it.

- Hold the phone sideways (landscape). If the picture is upside down or turned, set `video.rotate_deg` in the profile to 90, 180 or 270.
- Note the line under the switch in the app. "camera offers no 60 fps" means the app fell back to the fastest rate the camera reports to apps.

## V3: refusals and recovery

| Do | Expected |
|---|---|
| Turn the video switch off in the app | The window says that video is switched off. Switch on: the picture comes back by itself. |
| Close `rig run`, then start only `rig video` (app restarted before) | "Start 'rig run' first": only the PC that drives the car gets video. |
| Close the video window, wait 3 seconds | The phone's green camera dot goes away (camera off, saves battery and heat). |
| Press the phone's home button, then lock the screen | Video keeps running. |
| Turn the phone's Wi-Fi off for 5 seconds and on again | The picture freezes, then comes back by itself. |

## V4: measure the delay, light to screen

This is the honest number: it contains everything, from the light that enters the camera to the light of your monitor.

1. `rig run` is running, video is on in the app. Close the normal video window.
2. `dotnet run --project rig/RcSimBridge.Rig -- video --latency`
3. The window **switches between black and white about once per second.** (Flicker: if you are sensitive to flashing light, skip this test.)
4. Point the phone's camera at this window so that it fills the picture. The small picture at the bottom right shows what the camera sees. Keep it still.
5. Wait for about 50 measurements, then press Esc. The result is also printed in the terminal.

How it works: the PC knows when it switched the color and looks for the change in the picture that comes back. Both times come from the same PC clock, so no clock comparison is involved. The result includes the monitor's own delay and is rounded up to the next video frame, so single values vary by one frame (17 ms at 60 fps). Look at the median.

Write down the median, the 95 % value, frame rate, resolution, and the monitor's refresh rate. Then try other settings in the profile (for example 1920x1080, or 4000 kbit/s) and compare.

**"Camera to PC" in the normal window is a different, smaller number.** It starts when the camera captured the frame and ends when the PC hands the picture to the graphics card. It is good for watching changes while driving and shows where the time goes (encode, network, decode), but it does not contain the monitor.

## V5: video must not disturb the control link

**Wheels off the ground.** In `rig run`, watch "max gap" and "RTT".

1. Run without video for one minute. Note the largest max gap and the average RTT.
2. Turn video on and run for five minutes. Note the same numbers.
3. Close the app completely, open it, start `rig run`, then turn video on. Watch "max gap" **in the first seconds**. Repeat three times.

**Use only the numbers from the `rig run` terminal.** The video window shows other things: its "RTT" is the single latest value of the video connection (the terminal shows min, avg and max of the last 50 pings, about 10 seconds), and its "max" is the largest camera delay, not a control gap.

Expected: max gap stays far below 300 ms (the phone's network timeout). If it does not, lower `bitrate_kbps` first.

Why step 3: in the emulator the very first camera start after a boot froze the whole emulator for about 0.3 s (details below). If a phone does the same, its failsafe stops the car, which is safe but annoying. **Until this is tested, start the video before you drive.**

## V6: failsafes with video running

**Wheels off the ground**, video running, a little throttle. Repeat the two most important tests:

1. Turn off the PC's network: the wheels stop, as in Phase 2, N6.
2. Pull the USB cable between phone and ESP32: the motor stops, as in Phase 1, T6.

## V7: heat and battery

Run video for 20 minutes with the phone mounted as on the car. Note the battery level before and after, the frame rate at the end, and whether the window shows "PHONE HEAT LEVEL". Android reduces the speed when the phone gets hot, so frame rate and delay can get worse. If that happens, use 30 fps or 720p.

## Results

| Test | Date | Wi-Fi band / monitor Hz | Phone / Android | Result | Notes (size, fps, delay, gaps) |
|---|---|---|---|---|---|
| V1 | 2026-12-12 | PC only | none | pass | Android 24/24, rig 20/20, run during development |
| V2 | 2026-12-12 | 5Ghz 180Hz | S24U/16 | pass | 1280x720 60fps 8mbits 0  abt. 100ms |
| V3 | 2026-12-12 | 5Ghz 180Hz | S24U/16 | pass | Everything works |
| V4 | 2026-12-13 | 5Ghz 180Hz | S24U/16 | pass | median 83 ms min 65 max 165 50 samples, 0 missed |
| V5 | 2026-12-13 | 5Ghz 180Hz | S24U/16 | pass | Without video: max gap 53 ms, RTT min 4,2 avg 20,5 max 70,8 ms. With video, terminal: max gap 43 ms, RTT min 4,2 avg 6,7 max 10 ms. With video, video window: "max gap" 120 ms, RTT max 119 ms (120 is the largest camera delay, not a control gap) |
| V6 | 2026-12-13 | 5Ghz 180Hz | S24U/16 | pass | 1 & 2 behave like expected |
| V7 | 2026-12-13 | 5Ghz 180Hz | S24U/16 | pass | Battery: 73, 65 FPS 60 no heat warning |

## Emulator check (done during development, no hardware)

Android emulator (API 37 image, virtual camera, 1280x720 at 30 fps) against the rig program on the same PC. **The delays are not valid for a real phone**: there is no real camera, Wi-Fi or phone encoder.

- Picture and colors correct, no lost frames, no decoder errors. "Camera to PC" median 22 to 32 ms.
- Refusals (switched off, not the controller), app in the background, app restart while watching, and camera off after the window closes: all as expected.
- **1 % of all packets dropped on purpose:** the picture recovers every time, but about one third of the frames is missing (400 shown, 212 lost), because one lost packet costs all frames until the next key frame. If real Wi-Fi loses this much, the link needs error correction. V2 and V5 show whether it does.
- The rig's decoder was also checked with a 1920x1080 recording: one picture out for each frame in, correct size.
- Control link: max gap normally 12 to 37 ms with video. The first camera start after booting the emulator gave single gaps of 244 to 316 ms. A separate process on the emulator also paused for 330 ms in the same 6 second window, so most likely the whole emulator stalled, not the app (an inference, the times were not matched exactly). Three more fresh app starts stayed at or below 35 ms.
- A bug from Phase 2 was found and fixed: after the app restarted, the rig program showed "NO ANSWER" although the phone was driving, because it threw away the restarted packet numbers as old.
- Not covered: the `--latency` measurement with a real camera (only its calculation is unit tested), 60 fps, real Wi-Fi, heat.
