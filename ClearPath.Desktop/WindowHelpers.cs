using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.UI;

namespace ClearPath.Desktop;

internal static class WindowHelpers
{
    public static IntPtr Handle(this Window window) => WinRT.Interop.WindowNative.GetWindowHandle(window);

    /// <summary>How many physical pixels one layout unit is on the monitor this window is on.</summary>
    public static double Scale(this Window window) => NativeMethods.GetDpiForWindow(window.Handle()) / 96.0;

    /// <summary>The monitor the mouse pointer is on, which is where the person is looking.</summary>
    public static DisplayArea DisplayUnderCursor()
    {
        NativeMethods.GetCursorPos(out var cursor);
        return DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest);
    }

    /// <summary>Gives an ordinary window its title, icon, glass and size, and centres it on the monitor under the pointer.</summary>
    public static void Prepare(this Window window, string title, double width, double height, bool resizable = true)
    {
        window.Title = title;
        Glass.Dress(window);
        var appWindow = window.AppWindow;
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "clearpath.ico");
        if (File.Exists(iconPath)) appWindow.SetIcon(iconPath);
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = resizable;
            presenter.IsMaximizable = resizable;
        }

        var work = DisplayUnderCursor().WorkArea;
        // Move first so the size is calculated with the right monitor's scale.
        appWindow.Move(new PointInt32(work.X, work.Y));
        var scale = window.Scale();
        var pixelWidth = (int)Math.Min(width * scale, work.Width);
        var pixelHeight = (int)Math.Min(height * scale, work.Height);
        appWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - pixelWidth) / 2,
            work.Y + (work.Height - pixelHeight) / 2,
            pixelWidth,
            pixelHeight));
    }

    public static void BringToFront(this Window window)
    {
        window.AppWindow.Show();
        window.Activate();
        NativeMethods.SetForegroundWindow(window.Handle());
    }

    /// <summary>Reads "#RRGGBB" or "#AARRGGBB". Returns null for anything else, so a bad value falls back to the theme.</summary>
    public static Color? ParseColor(string? value)
    {
        var hex = value?.Trim().TrimStart('#') ?? "";
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var number)) return null;
        var alpha = hex.Length == 8 ? (byte)(number >> 24) : (byte)0xFF;
        return Color.FromArgb(alpha, (byte)(number >> 16), (byte)(number >> 8), (byte)number);
    }
}
