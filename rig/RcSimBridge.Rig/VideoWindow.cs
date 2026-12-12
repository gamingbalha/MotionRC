using System.Net;
using SDL;
using static SDL.SDL3;

namespace RcSimBridge.Rig;

/// <summary>'rig video': shows the phone's camera. A separate program from 'rig run', so it cannot disturb the driving.</summary>
internal static unsafe class VideoWindow
{
    public static int Show(IPAddress phone, int rotate, bool latency, Func<bool> stop)
    {
        SDL_SetHint("SDL_NO_SIGNAL_HANDLERS"u8, "1"u8); // Ctrl+C belongs to .NET, see Joysticks
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO)) return Fail("SDL_Init");
        SDL_Window* window;
        SDL_Renderer* renderer;
        if (!SDL_CreateWindowAndRenderer("RC Sim Bridge video"u8, 1280, 720, SDL_WindowFlags.SDL_WINDOW_RESIZABLE, &window, &renderer))
            return Fail("window");
        SDL_SetRenderVSync(renderer, 0); // show every picture at once instead of waiting for the next screen refresh

        var wake = SDL_RegisterEvents(1);
        using var link = new VideoLink(phone, () =>
        {
            var e = new SDL_Event { type = wake };
            SDL_PushEvent(&e); // allowed from any thread
        });
        var stats = new VideoStats(link);
        var meter = latency ? new FlashMeter(Random.Shared.Next) : null;
        var picture = new Picture();
        SDL_Texture* texture = null;
        int texW = 0, texH = 0;
        bool showStats = true, fullscreen = false, quit = false;

        while (!quit && !stop())
        {
            SDL_Event ev;
            // Wakes up at once for a new picture. Otherwise redraws now and then, for the texts and the flashes.
            if (SDL_WaitEventTimeout(&ev, meter != null ? 1 : 100))
            {
                do
                {
                    if (ev.Type == SDL_EventType.SDL_EVENT_QUIT) quit = true;
                    if (ev.Type != SDL_EventType.SDL_EVENT_KEY_DOWN) continue;
                    if (ev.key.key == SDL_Keycode.SDLK_ESCAPE) quit = true;
                    if (ev.key.key == SDL_Keycode.SDLK_S) showStats = !showStats;
                    if (ev.key.key == SDL_Keycode.SDLK_F) SDL_SetWindowFullscreen(window, fullscreen = !fullscreen);
                } while (SDL_PollEvent(&ev));
            }

            var isNew = link.TryTake(ref picture);
            if (isNew)
            {
                if (texture == null || texW != picture.Width || texH != picture.Height)
                {
                    if (texture != null) SDL_DestroyTexture(texture);
                    (texW, texH) = (picture.Width, picture.Height);
                    texture = SDL_CreateTexture(renderer, SDL_PixelFormat.SDL_PIXELFORMAT_NV12, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, texW, texH);
                    if (texture == null) return Fail("texture");
                }
                fixed (byte* p = picture.Data)
                    SDL_UpdateNVTexture(texture, null, p, picture.Stride, p + picture.ColorOffset, picture.Stride);
            }

            var due = meter != null && meter.Due((long)Protocol.NowUs());
            if (meter != null && !isNew && !due) continue; // nothing to draw, keep the timing tight
            var white = meter != null && meter.White != due; // the color after a switch that is due now
            var shade = (byte)(white ? 255 : 0);
            SDL_SetRenderDrawColor(renderer, shade, shade, shade, 255);
            SDL_RenderClear(renderer);

            int winW, winH;
            SDL_GetRenderOutputSize(renderer, &winW, &winH);
            if (texture != null)
            {
                // While measuring, the video is only a small preview: it shows the flashes too, with the delay.
                var area = meter == null ? new SDL_FRect { w = winW, h = winH } : new SDL_FRect { x = winW * 0.8f, y = winH * 0.8f, w = winW * 0.2f, h = winH * 0.2f };
                var dst = Fit(texW, texH, rotate, area);
                SDL_RenderTextureRotated(renderer, texture, null, &dst, rotate, null, SDL_FlipMode.SDL_FLIP_NONE);
            }

            var lines = meter != null ? MeterLines(meter, link) : stats.Lines(texture != null);
            if (showStats || texture == null || stats.Problem != null) Draw(renderer, lines, meter != null);
            SDL_RenderPresent(renderer);

            var now = (long)Protocol.NowUs();
            if (isNew)
            {
                stats.Shown(picture, now);
                meter?.Shown(FlashMeter.Brightness(picture), now);
            }
            if (due) meter!.Switched(now);
        }

        SDL_Quit();
        Console.WriteLine(meter != null ? "Light to screen: " + meter.Report() : stats.Summary());
        return link.Error == null ? 0 : 1;
    }

    /// <summary>'rig video --check': no window, decodes some frames and prints the numbers.</summary>
    public static int Check(IPAddress phone, int frames, Func<bool> stop)
    {
        using var arrived = new AutoResetEvent(false);
        using var link = new VideoLink(phone, () => arrived.Set());
        var stats = new VideoStats(link);
        var picture = new Picture();
        var end = Environment.TickCount64 + 10_000 + frames * 100L;
        while (stats.TotalShown < frames && Environment.TickCount64 < end && !stop())
        {
            if (arrived.WaitOne(100) && link.TryTake(ref picture)) stats.Shown(picture, (long)Protocol.NowUs());
        }
        foreach (var l in stats.Lines(stats.TotalShown > 0)) Console.WriteLine(l);
        Console.WriteLine(stats.Summary());
        if (stats.TotalShown > 0) Console.WriteLine($"Picture: {picture.Width}x{picture.Height}, average brightness {FlashMeter.Brightness(picture):F0}");
        return stats.TotalShown >= frames ? 0 : 1;
    }

    /// <summary>Largest centered rectangle with the video's shape. SDL rotates around its middle, so it is given unrotated.</summary>
    internal static SDL_FRect Fit(int w, int h, int rotate, SDL_FRect area)
    {
        var turned = rotate is 90 or 270;
        var scale = Math.Min(area.w / (turned ? h : w), area.h / (turned ? w : h));
        return new SDL_FRect { x = area.x + (area.w - w * scale) / 2, y = area.y + (area.h - h * scale) / 2, w = w * scale, h = h * scale };
    }

    private static List<string> MeterLines(FlashMeter m, VideoLink link)
    {
        var lines = new List<string> { "DELAY TEST: fill the camera's picture with this window.", "Light to screen: " + m.Report() };
        if (m.Contrast < 25) lines.Add("No flashes seen yet. Bottom right: what the camera sees.");
        if (link.Error != null) lines.Add(link.Error);
        return lines;
    }

    private static void Draw(SDL_Renderer* renderer, List<string> lines, bool gray)
    {
        const float scale = 2; // SDL's built-in debug font has 8x8 pixels
        SDL_SetRenderScale(renderer, scale, scale);
        for (var i = 0; i < lines.Count; i++)
        {
            var box = new SDL_FRect { x = 3, y = 3 + i * 10, w = lines[i].Length * 8 + 4, h = 10 };
            SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
            SDL_RenderFillRect(renderer, &box);
            var c = (byte)(gray ? 128 : 255);
            SDL_SetRenderDrawColor(renderer, c, c, c, 255);
            SDL_RenderDebugText(renderer, 5, 4 + i * 10, lines[i]);
        }
        SDL_SetRenderScale(renderer, 1, 1);
    }

    private static int Fail(string what)
    {
        Console.Error.WriteLine($"Video window: {what} failed: {SDL_GetError()}");
        return 1;
    }
}

/// <summary>Numbers for the overlay, averaged over one second.</summary>
internal sealed class VideoStats(VideoLink link)
{
    private long start = (long)Protocol.NowUs(), bytes, count, delaySum, delayMax, decodeSum;
    private double fps, mbps, delay, worst, decode;
    private readonly List<double> allDelays = [];

    public long TotalShown { get; private set; }

    public void Shown(Picture p, long nowUs)
    {
        TotalShown++;
        count++;
        decodeSum += Interlocked.Read(ref link.DecodeUs);
        var offset = Interlocked.Read(ref link.ClockOffsetUs);
        if (offset != long.MinValue)
        {
            var d = nowUs + offset - (long)p.CaptureUs;
            delaySum += d;
            delayMax = Math.Max(delayMax, d);
            if (allDelays.Count < 1_000_000) allDelays.Add(d / 1000.0);
        }
        var dt = nowUs - start;
        if (dt < 1_000_000) return;
        var b = Interlocked.Read(ref link.Bytes);
        fps = count * 1e6 / dt;
        mbps = (b - bytes) * 8.0 / dt;
        delay = delaySum / 1000.0 / count;
        worst = delayMax / 1000.0;
        decode = decodeSum / 1000.0 / count;
        (start, bytes, count, delaySum, delayMax, decodeSum) = (nowUs, b, 0, 0, 0, 0);
    }

    /// <summary>Why there is no video, in words, or null.</summary>
    public string? Problem
    {
        get
        {
            if (link.Error != null) return link.Error;
            if (link.StatusAgeMs is null or > 1000) return "No answer from the phone. Check app, IP, Wi-Fi and firewall.";
            return link.Status?.State switch
            {
                0 => "Video is switched off: turn on 'Video to the PC' in the app.",
                1 => "Start 'rig run' first: only the driving PC gets video.",
                4 => "Camera or encoder error, the app shows the reason.",
                _ => null,
            };
        }
    }

    public List<string> Lines(bool running)
    {
        var lines = new List<string>();
        if (Problem is { } p) lines.Add(p);
        else if (!running) lines.Add("Waiting for the first picture...");
        if (running && link.Status is { } s)
        {
            var heat = s.Thermal is > 0 and < 255 ? $" | PHONE HEAT LEVEL {s.Thermal} of 6" : "";
            lines.Add($"{s.Width}x{s.Height} {fps:F0}/{s.Fps} fps | {mbps:F1} Mbit/s | lost {Interlocked.Read(ref link.FramesLost)}{heat}");
            lines.Add($"Camera to PC: {delay:F0} ms (max {worst:F0}) | encode {s.EncodeUs / 1000.0:F0} | decode {decode:F0} | RTT {Interlocked.Read(ref link.RttUs) / 1000.0:F0}");
        }
        return lines;
    }

    public string Summary()
    {
        var d = allDelays.Order().ToArray();
        var ms = d.Length == 0 ? "-" : $"median {d[d.Length / 2]:F1} ms, 95 % under {d[d.Length * 95 / 100]:F1} ms, max {d[^1]:F1} ms";
        return $"Video: {TotalShown} pictures shown, {Interlocked.Read(ref link.FramesLost)} lost, {Interlocked.Read(ref link.DecodeErrors)} decode errors. Camera to PC: {ms}";
    }
}
