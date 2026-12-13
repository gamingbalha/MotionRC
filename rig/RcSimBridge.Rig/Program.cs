using System.Diagnostics;
using System.Net;
using RcSimBridge.Rig;

// RC Sim Bridge rig program: reads wheel and pedals, sends them to the phone. Usage: rig/README.md.
Console.OutputEncoding = System.Text.Encoding.UTF8; // for "µs"
return args.FirstOrDefault() switch
{
    "axes" => Commands.Axes(),
    "run" => await Commands.Run(args[1..]),
    "video" => await Commands.Video(args[1..]),
    "simhub-test" => Commands.SimHubTest(args[1..]),
    _ => Commands.Help(),
};

internal static class Commands
{
    public static int Help()
    {
        Console.WriteLine("""
            Usage:
              rig axes
                  Live view of all wheel and pedal axes. Use it to find the axis numbers for the profile.
              rig run [--profile <file>] [--phone <ip[:port]>] [--video]
                  Drive the car.
                  --profile  car profile (default: profiles/default.json, so run it from the repo root)
                  --phone    phone address shown in the app. Without it the phone is found via mDNS.
                  --video    also open the video window
              rig video [--profile <file>] [--phone <ip>] [--latency | --check <frames>]
                  Show the phone's camera. Needs 'rig run' on the same PC and the video switch in the app.
                  Keys: F full screen, S numbers on / off, Esc quit.
                  --latency  measure the delay from light to screen: point the camera at the window
                  --check    no window: receive that many frames, print the numbers
              rig simhub-test [--profile <file>]
                  Send a slow test movement to SimHub, one axis after the other. Needs no phone.
                  Careful: if motion is enabled in SimHub, a connected motion rig moves.
            """);
        return 2;
    }

    private static volatile bool stop;

    private static void StopOnCtrlC() => Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true; // leave the loop cleanly instead of killing the process
        stop = true;
    };

    private static long Ns() => Stopwatch.GetElapsedTime(0).Ticks * 100;

    public static int Axes()
    {
        StopOnCtrlC();
        using var joy = new Joysticks();
        Screen.Start();
        var lastRescan = Ns();
        while (!stop)
        {
            joy.Update();
            if (Ns() - lastRescan > 1_000_000_000)
            {
                joy.Rescan();
                lastRescan = Ns();
            }
            var lines = new List<string> { "Move each control and note its device and axis number. Ctrl+C to quit.",
                "Raw values: the profile's invert, deadzone and curve are applied only in 'run'.", "" };
            if (joy.Devices.Count == 0)
                lines.Add("No wheel or joystick found. Check that Windows sees it (Win+R, joy.cpl).");
            foreach (var d in joy.Devices)
            {
                lines.Add($"\"{d.Name}\" ({d.Axes} axes)");
                for (var a = 0; a < d.Axes; a++)
                {
                    var raw = Joysticks.ReadAxis(d, a);
                    var bar = new string('#', (raw + 32768) * 30 / 65535);
                    lines.Add($"  axis {a,2}: {raw,6}  |{bar,-30}|");
                }
            }
            Screen.Draw(lines);
            Thread.Sleep(50);
        }
        return 0;
    }

    public static async Task<int> Run(string[] args)
    {
        var profilePath = Path.Combine("profiles", "default.json");
        string? phoneArg = null;
        var video = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Length: profilePath = args[++i]; break;
                case "--phone" when i + 1 < args.Length: phoneArg = args[++i]; break;
                case "--video": video = true; break;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return Help();
            }
        }

        RigProfile profile;
        byte[] json;
        try
        {
            (profile, json) = ProfileLoader.Load(profilePath);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Cannot load the profile: {e.Message}");
            return 1;
        }

        if (await FindPhone(phoneArg) is not { } phone) return 1;

        StopOnCtrlC();
        // Its own process: whatever happens to the video, the control loop below keeps running.
        // Ctrl+C reaches both, they share this console.
        if (video) Process.Start(Environment.ProcessPath!, ["video", "--profile", profilePath, "--phone", phone.Address.ToString()]);
        using var joy = new Joysticks();
        using var link = new PhoneLink(phone);
        var map = profile.Motion ?? new MotionMap();
        var motion = new MotionProcessor(map);
        var problem = map.SimHubAddress == null ? "off (motion.simhub is empty)" : SimHubSender.Register();
        using var simHub = map.SimHubAddress is { } address ? new SimHubSender(address) : null;
        using var output = new MotionOutput(motion, link, simHub); // disposed after the car got its neutral below
        Drive(profile, json, joy, link, motion, output, "SimHub:   " + (problem ?? $"sending to {map.Simhub}"));

        // Stop the car at once instead of waiting for the phone's network timeout.
        for (var i = 0; i < 5; i++)
        {
            link.SendControl(0, 0, 0);
            Thread.Sleep(10);
        }
        Console.WriteLine("Stopped, neutral sent.");
        return 0;
    }

    /// <summary>Moves one axis at a time, to check directions in SimHub without phone and car.</summary>
    public static int SimHubTest(string[] args)
    {
        var profilePath = Path.Combine("profiles", "default.json");
        if (args is ["--profile", var file]) profilePath = file;
        else if (args.Length > 0) return Help();
        MotionMap map;
        try
        {
            map = ProfileLoader.Load(profilePath).Profile.Motion ?? new MotionMap();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Cannot load the profile: {e.Message}");
            return 1;
        }
        if (map.SimHubAddress is not { } address)
        {
            Console.Error.WriteLine("motion.simhub is empty in this profile: SimHub output is off.");
            return 1;
        }
        Console.WriteLine(SimHubSender.Register() ?? $"Sending to SimHub at {address}. Ctrl+C stops.");

        StopOnCtrlC();
        using var simHub = new SimHubSender(address);
        (string Text, CarMotion Peak)[] steps =
        [
            ("nothing, level", default),
            ("pitch: nose up, then down", new(0, 0, 0, 10, 0, 0)),
            ("roll: right side down, then left", new(0, 0, 0, 0, 10, 0)),
            ("surge: speeding up, then braking", new(5, 0, 0, 0, 0, 0)),
            ("sway: pushed to the left (left turn), then right", new(0, 5, 0, 0, 0, 0)),
            ("heave: up, then down", new(0, 0, 5, 0, 0, 0)),
            ("yaw: turning left, then right", new(0, 0, 0, 0, 0, 60)),
        ];
        double k = 0;
        CarMotion peak = default;
        foreach (var (text, next) in steps)
        {
            if (stop) break;
            Console.WriteLine(text);
            peak = next;
            for (var i = 0; i < 600 && !stop; i++) // 6 s: a full sine, then 2 s rest
            {
                k = i < 400 ? Math.Sin(i * 2 * Math.PI / 400) : 0;
                simHub.Send(peak.Scale(k));
                SDL.SDL3.SDL_DelayPrecise(10_000_000); // Thread.Sleep would take 15 ms
            }
        }
        for (var i = 50; i > 0; i--) // stopped in the middle: back to level, no jump
        {
            simHub.Send(peak.Scale(k * i / 50));
            SDL.SDL3.SDL_DelayPrecise(10_000_000);
        }
        for (var i = 0; i < 3; i++) simHub.Send(default, paused: true, running: false);
        return 0;
    }

    public static async Task<int> Video(string[] args)
    {
        var profilePath = Path.Combine("profiles", "default.json");
        string? phoneArg = null;
        var latency = false;
        var check = 0;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Length: profilePath = args[++i]; break;
                case "--phone" when i + 1 < args.Length: phoneArg = args[++i]; break;
                case "--latency": latency = true; break;
                case "--check" when i + 1 < args.Length && int.TryParse(args[i + 1], out check) && check > 0: i++; break;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return Help();
            }
        }

        int rotate;
        try
        {
            rotate = ProfileLoader.Load(profilePath).Profile.Video?.RotateDeg ?? 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Cannot load the profile: {e.Message}");
            return 1;
        }
        if (await FindPhone(phoneArg) is not { } phone) return 1;
        StopOnCtrlC();
        return check > 0 ? VideoWindow.Check(phone.Address, check, () => stop) : RunOnNewThread(() => VideoWindow.Show(phone.Address, rotate, latency, () => stop));
    }

    /// <summary>Windows ties a window to the thread that made it. After an await we may be on a pool thread, so use our own.</summary>
    private static int RunOnNewThread(Func<int> work)
    {
        var result = 1;
        var t = new Thread(() => result = work());
        t.Start();
        t.Join();
        return result;
    }

    /// <summary>The phone from --phone, or the only one found via mDNS. Explains the problem and returns null otherwise.</summary>
    private static async Task<IPEndPoint?> FindPhone(string? phoneArg)
    {
        if (phoneArg != null)
        {
            if (!IPEndPoint.TryParse(phoneArg, out var ep))
            {
                Console.Error.WriteLine($"Not an IP address: {phoneArg}");
                return null;
            }
            if (ep.Port == 0) ep.Port = Protocol.Port;
            return ep;
        }

        Console.WriteLine("Searching for the phone via mDNS (3 s). Allow the firewall prompt if Windows shows one.");
        var found = await PhoneLink.DiscoverAsync(TimeSpan.FromSeconds(3));
        if (found.Count == 1) return found[0].Endpoint;
        Console.Error.WriteLine(found.Count == 0
            ? "No phone found. Is the app running and on the same Wi-Fi? Or pass --phone <ip> as shown in the app."
            : "More than one phone found, pick one with --phone:");
        foreach (var (name, endpoint) in found) Console.Error.WriteLine($"  {endpoint}  {name}");
        return null;
    }

    private static void Drive(RigProfile profile, byte[] json, Joysticks joy, PhoneLink link, MotionProcessor motion, MotionOutput output, string simHub)
    {
        var input = profile.Input;
        var configId = (uint)Random.Shared.NextInt64(1, uint.MaxValue); // new per run, never 0
        var latch = new ThrottleLatch();
        var periodNs = 1_000_000_000L / profile.ControlRateHz;
        long lastPing = 0, lastConfig = 0, lastDraw = 0, lastRescan = Ns(), rateStart = Ns(), rateCount = 0;
        double sendRate = 0;
        var next = Ns();
        Screen.Start();

        while (!stop)
        {
            var now = Ns();
            joy.Update();
            if (now - lastRescan > 1_000_000_000)
            {
                joy.Rescan();
                lastRescan = now;
            }

            // Any missing or ambiguous device or axis: send neutral. Never treat a missing value as a pedal position.
            // Non-short-circuit & so every axis is checked and every out value assigned.
            // A re-plugged wheel can report bogus pedal values while it starts up (G29: during its calibration),
            // including a "released" reading that would free the latch. Ignore all input until it has settled.
            var settleLeft = input.SettleMs - (Environment.TickCount64 - joy.LastOpenMs);
            var ok = settleLeft <= 0
                     & joy.TryRead(input.Steering, out var rawSteer, out var p1)
                     & joy.TryRead(input.Throttle, out var rawThrottle, out var p2)
                     & joy.TryRead(input.Brake, out var rawBrake, out var p3);
            var problem = settleLeft > 0 ? $"waiting {settleLeft / 1000.0:F1} s for a newly connected device to settle"
                : p1 != null ? "steering: " + p1 : p2 != null ? "throttle: " + p2 : p3 != null ? "brake: " + p3 : null;
            var s = ok ? Mapping.Steering(rawSteer, input.Steering) : 0;
            var t = ok ? Mapping.Pedal(rawThrottle, input.Throttle) : 0;
            var b = ok ? Mapping.Pedal(rawBrake, input.Brake) : 0;
            var steer = Mapping.ToProtocol(s);
            var throttle = latch.Apply((ushort)Mapping.ToProtocol(t), ok);
            var brake = (ushort)Mapping.ToProtocol(b);
            link.SendControl(steer, throttle, brake);
            rateCount++;

            if (now - lastPing >= 200_000_000)
            {
                lastPing = now;
                link.SendPing();
            }

            // Push the profile until the phone confirms it. No status for 1 s (phone restarted,
            // other controller took over) means push again.
            var st = link.Status;
            var confirmed = st != null && st.ConfigId == configId && link.StatusAgeMs < 1000;
            if (!confirmed && now - lastConfig >= 500_000_000)
            {
                lastConfig = now;
                link.SendConfig(configId, json);
            }

            if (now - rateStart >= 1_000_000_000)
            {
                sendRate = rateCount * 1e9 / (now - rateStart);
                (rateStart, rateCount) = (now, 0);
            }
            if (now - lastDraw >= (Console.IsOutputRedirected ? 1_000_000_000 : 250_000_000))
            {
                lastDraw = now;
                while (!Console.IsInputRedirected && Console.KeyAvailable)
                    if (Console.ReadKey(true).Key == ConsoleKey.L) motion.Level();
                var lines = StatusLines(profile, joy, link, problem, s, t, b, latch.Latched, sendRate, confirmed);
                lines.AddRange(MotionLines(link, motion, output.Latest));
                lines.Add(simHub);
                Screen.Draw(lines);
            }

            next += periodNs;
            var wait = next - Ns();
            if (wait > 0) SDL.SDL3.SDL_DelayPrecise((ulong)wait);
            else if (wait < -5 * periodNs) next = Ns(); // fell far behind (PC stalled): restart the clock, no burst
        }
    }

    private static List<string> MotionLines(PhoneLink link, MotionProcessor motion, CarMotion m)
    {
        var imu = link.Imu;
        return
        [
            "",
            motion.Problem is { } p
                ? $"Motion:   OFF, {p}"
                : $"Motion:   surge {m.Surge,6:F2} | sway {m.Sway,6:F2} | heave {m.Heave,6:F2} m/s² | pitch {m.Pitch,6:F1} | roll {m.Roll,6:F1}° | yaw {m.YawRate,6:F0} °/s",
            $"          sensors {imu.Rate,5:F1} /s, lost {Interlocked.Read(ref link.ImuLost)} | sensor to PC {imu.AgeMs:F1} ms | output {motion.OutputAgeMs:F0} ms after the movement | L = level again",
        ];
    }

    private static List<string> StatusLines(RigProfile p, Joysticks joy, PhoneLink link, string? inputProblem,
        double s, double t, double b, bool rigLatch, double sendRate, bool confirmed)
    {
        var lines = new List<string>
        {
            $"RC Sim Bridge rig | profile \"{p.Name}\" | phone {link.Phone} | Ctrl+C stops (sends neutral)",
            "",
            "Devices:  " + (joy.Devices.Count == 0 ? "none" : string.Join(", ", joy.Devices.Select(d => $"\"{d.Name}\" ({d.Axes} axes)"))),
            inputProblem == null
                ? $"Input:    steering {s,6:F3} | throttle {t,5:F3} | brake {b,5:F3}"
                : $"Input:    SENDING NEUTRAL, {inputProblem} (see 'rig axes' and the profile's input section)",
        };
        if (rigLatch) lines.Add("          Throttle held at 0 until the pedal is released (start or device lost)");
        lines.Add($"Sending:  {sendRate,5:F1} /s (profile {p.ControlRateHz} Hz)");

        var st = link.Status;
        var age = link.StatusAgeMs;
        if (st == null || age is null or > 1000)
        {
            lines.Add(age == null
                ? "Phone:    no answer yet. Check the IP, the Wi-Fi and the Windows firewall."
                : $"Phone:    NO ANSWER for {age / 1000:F1} s (the phone sends neutral after its timeout)");
            return lines;
        }
        var phoneState = st.PhoneState < Protocol.PhoneStates.Length ? Protocol.PhoneStates[st.PhoneState] : $"state {st.PhoneState}";
        var esp = st.Esp32State < Protocol.Esp32States.Length ? Protocol.Esp32States[st.Esp32State] : "unknown";
        lines.Add($"Phone:    {phoneState} | USB {(st.Usb ? "connected" : "NOT CONNECTED")} | ESP32 {esp}, config {(st.Esp32ConfigOk ? "OK" : "not yet")}");
        lines.Add($"          profile {(confirmed ? "confirmed" : "sending...")}{(st.ConfigRejected ? " | PHONE REJECTED THE PROFILE (see logcat)" : "")}" +
                  $"{(st.Latched ? " | phone throttle latch ON: release the pedal" : "")}");
        lines.Add($"          steering {st.SteerUs} µs | ESC {st.EscUs} µs | phone to ESP32 USB RTT {st.UsbRttUs / 1000.0:F1} ms");

        var rtt = link.RttSnapshot();
        lines.Add(rtt.Length == 0
            ? "RTT:      -"
            : $"RTT:      last {rtt[^1]:F1} | min {rtt.Min():F1} | avg {rtt.Average():F1} | max {rtt.Max():F1} ms (PC to phone and back)");
        var total = st.ControlRx + st.ControlLost;
        var lossPct = total == 0 ? 0 : 100.0 * st.ControlLost / total;
        lines.Add($"Loss:     PC to phone {lossPct:F2} % (lost {st.ControlLost}, late {st.ControlOld}) | " +
                  $"phone to PC status lost {Interlocked.Read(ref link.StatusLost)} | max gap {st.MaxGapMs} ms");
        return lines;
    }
}

/// <summary>Redraws a block of lines in place, without flicker.</summary>
internal static class Screen
{
    private static int lastCount;

    public static void Start()
    {
        if (Console.IsOutputRedirected) return;
        Console.Clear();
        Console.CursorVisible = false;
    }

    public static void Draw(List<string> lines)
    {
        if (Console.IsOutputRedirected)
        {
            Console.WriteLine(string.Join(" | ", lines.Where(l => l.Length > 0)));
            return;
        }
        var width = Math.Max(Console.WindowWidth - 1, 20);
        Console.SetCursorPosition(0, 0);
        for (var i = 0; i < Math.Max(lines.Count, lastCount); i++)
        {
            var l = i < lines.Count ? lines[i] : "";
            Console.WriteLine(l.Length > width ? l[..width] : l.PadRight(width));
        }
        lastCount = lines.Count;
    }
}
