using System.Runtime.InteropServices;
using Avalonia;

namespace ClearPath.Desktop;

/// <summary>Where the mouse pointer is. Avalonia does not say, so each system is asked directly.</summary>
internal static class NativePointer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacPoint
    {
        public double X;
        public double Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out WindowsPoint point);

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGEventCreate(IntPtr source);

    [DllImport(CoreGraphics)]
    private static extern MacPoint CGEventGetLocation(IntPtr eventRef);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr reference);

    /// <summary>The pointer's position on the desktop (pixels on Windows, points on macOS), or null when it cannot be read.</summary>
    public static Point? Position()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return GetCursorPos(out var point) ? new Point(point.X, point.Y) : null;
            if (OperatingSystem.IsMacOS())
            {
                var reference = CGEventCreate(IntPtr.Zero);
                if (reference == IntPtr.Zero) return null;
                try
                {
                    var location = CGEventGetLocation(reference);
                    return new Point(location.X, location.Y);
                }
                finally
                {
                    CFRelease(reference);
                }
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Fall through: the caller uses the main screen.
        }
        return null;
    }
}

/// <summary>
/// macOS only lets an app see other apps' windows in a screenshot once the person has allowed it under
/// System Settings › Privacy &amp; Security › Screen &amp; System Audio Recording.
/// </summary>
internal static class MacScreenAccess
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGPreflightScreenCaptureAccess();

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGRequestScreenCaptureAccess();

    /// <summary>True when screenshots may be taken. When the system cannot be asked, the attempt is simply made.</summary>
    public static bool IsAllowed()
    {
        try
        {
            return CGPreflightScreenCaptureAccess();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    /// <summary>Has macOS ask the person, which it does once. The answer takes effect the next time ClearPath starts.</summary>
    public static void Ask()
    {
        try
        {
            CGRequestScreenCaptureAccess();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Nothing to ask with on this version of macOS.
        }
    }
}
