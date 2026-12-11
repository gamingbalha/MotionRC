using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace RcSimBridge.Rig;

/// <summary>Wheels and pedals through SDL3's joystick API, polled (no event loop).</summary>
internal sealed unsafe class Joysticks : IDisposable
{
    public sealed record Device(string Name, int Axes, nint Handle);

    private readonly List<Device> open = [];

    public Joysticks()
    {
        // A console app has no focused window. Without this hint SDL may ignore joystick input.
        fixed (byte* name = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS"u8)
        fixed (byte* one = "1"u8)
        {
            SDL_SetHint(name, one);
        }
        // SDL otherwise installs its own Ctrl+C handler, which swallows Ctrl+C before .NET sees it.
        fixed (byte* name = "SDL_NO_SIGNAL_HANDLERS"u8)
        fixed (byte* one = "1"u8)
        {
            SDL_SetHint(name, one);
        }
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_JOYSTICK)) throw new InvalidOperationException("SDL_Init failed: " + Text(Unsafe_SDL_GetError()));
        // Polling: SDL_UpdateJoysticks() then reads the devices and notices plug / unplug.
        SDL_SetJoystickEventsEnabled(false);
        Rescan();
    }

    public IReadOnlyList<Device> Devices => open;

    /// <summary>Environment.TickCount64 when a device was last opened (start or re-plug).</summary>
    public long LastOpenMs { get; private set; }

    /// <summary>Reads the current state of all devices. Call every loop, on the thread that created this.</summary>
    public void Update() => SDL_UpdateJoysticks();

    /// <summary>Closes unplugged devices and opens new ones. Call about once a second.</summary>
    public void Rescan()
    {
        open.RemoveAll(d =>
        {
            if (SDL_JoystickConnected(J(d))) return false;
            SDL_CloseJoystick(J(d));
            return true;
        });
        using var ids = SDL_GetJoysticks();
        if (ids == null) return;
        for (var i = 0; i < ids.Count; i++)
        {
            var j = SDL_OpenJoystick(ids[i]);
            if (j == null) continue;
            var handle = (nint)j;
            // Opening an already open joystick returns the same handle (reference counted).
            if (open.Any(d => d.Handle == handle))
            {
                SDL_CloseJoystick(j);
                continue;
            }
            LastOpenMs = Environment.TickCount64;
            open.Add(new Device(Text(Unsafe_SDL_GetJoystickName(j)), SDL_GetNumJoystickAxes(j), handle));
        }
    }

    /// <summary>
    /// Raw value of a mapped axis. False (with the reason) if the device is missing or ambiguous
    /// or the axis does not exist: the caller must send neutral.
    /// </summary>
    public bool TryRead(AxisMap m, out short raw, out string? problem)
    {
        raw = 0;
        var (index, count) = Mapping.MatchDevice(open.Select(d => d.Name).ToList(), m.Device);
        problem = count switch
        {
            0 => m.Device == "" ? "no controller found" : $"no controller name contains \"{m.Device}\"",
            > 1 => $"{count} controllers match \"{m.Device}\", set a unique \"device\" name",
            _ => null,
        };
        if (problem != null) return false;
        var d = open[index];
        if (m.Axis >= d.Axes) problem = $"\"{d.Name}\" has no axis {m.Axis}";
        else if (!SDL_JoystickConnected(J(d))) problem = $"\"{d.Name}\" disconnected";
        if (problem != null) return false;
        raw = SDL_GetJoystickAxis(J(d), m.Axis);
        return true;
    }

    public static short ReadAxis(Device d, int axis) => SDL_GetJoystickAxis(J(d), axis);

    private static SDL_Joystick* J(Device d) => (SDL_Joystick*)d.Handle;

    private static string Text(byte* s) => Marshal.PtrToStringUTF8((nint)s) ?? "";

    public void Dispose()
    {
        foreach (var d in open) SDL_CloseJoystick(J(d));
        open.Clear();
        SDL_Quit();
    }
}
