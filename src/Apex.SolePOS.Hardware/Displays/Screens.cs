using System.Runtime.InteropServices;

namespace Apex.SolePOS.Hardware.Displays;

/// <summary>A screen connected to this computer, in physical pixels.</summary>
/// <param name="DeviceName">The Windows display name, such as <c>\\.\DISPLAY2</c>.</param>
public sealed record ScreenInfo(string DeviceName, int Left, int Top, int Width, int Height, bool IsPrimary)
{
    /// <summary>"Screen 2 (1920 × 1080)", or "Main screen (1366 × 768)".</summary>
    public string Text => (IsPrimary ? "Main screen" : "Screen " + Number) + $" ({Width} × {Height})";

    private string Number => DeviceName.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase) ? DeviceName[11..] : DeviceName;
}

/// <summary>The screens Windows knows about, and placing a window on one of them (for the customer display).</summary>
public static partial class Screens
{
    /// <summary>Every connected screen, the main one first. Never throws: an empty list when Windows cannot tell.</summary>
    public static IReadOnlyList<ScreenInfo> All()
    {
        var screens = new List<ScreenInfo>();
        var handle = GCHandle.Alloc(screens);
        try
        {
            unsafe
            {
                NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, &OnMonitor, GCHandle.ToIntPtr(handle));
            }
        }
        catch (Exception ex) when (ex is ExternalException or EntryPointNotFoundException or DllNotFoundException)
        {
            return [];
        }
        finally
        {
            handle.Free();
        }

        return [.. screens.OrderByDescending(s => s.IsPrimary).ThenBy(s => s.Left).ThenBy(s => s.Top)];
    }

    [UnmanagedCallersOnly]
    private static unsafe int OnMonitor(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data)
    {
        if (GCHandle.FromIntPtr(data).Target is not List<ScreenInfo> screens)
        {
            return 0;
        }

        var info = new MonitorInfoEx { Size = sizeof(MonitorInfoEx) };
        if (NativeMethods.GetMonitorInfo(monitor, &info))
        {
            var r = info.Monitor;
            screens.Add(new ScreenInfo(new string(info.Device), r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (info.Flags & 1) != 0));
        }

        return 1; // go on with the next screen
    }

    /// <summary>
    /// The screen for the customer display: the one named, or else the first that is not the main screen. Null when
    /// there is no second screen (the display then stays off; the till works as usual).
    /// </summary>
    public static ScreenInfo? ForCustomerDisplay(string? deviceName)
    {
        var all = All();
        return all.FirstOrDefault(s => !s.IsPrimary && string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(s => !s.IsPrimary);
    }

    /// <summary>Moves a window (by its handle) onto the screen, covering it; physical pixels, so any scaling works.</summary>
    public static bool MoveTo(IntPtr window, ScreenInfo screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        const uint noZOrder = 0x0004;
        const uint noActivate = 0x0010;
        return NativeMethods.SetWindowPos(window, IntPtr.Zero, screen.Left, screen.Top, screen.Width, screen.Height, noZOrder | noActivate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        public fixed char Device[32];
    }

    private static unsafe partial class NativeMethods
    {
        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, int> callback, IntPtr data);

        [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetMonitorInfo(IntPtr monitor, MonitorInfoEx* info);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
