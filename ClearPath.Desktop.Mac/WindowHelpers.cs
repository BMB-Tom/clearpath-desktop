using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace ClearPath.Desktop;

internal static class WindowHelpers
{
    /// <summary>The screen the mouse pointer is on, which is where the person is looking. The main screen when that cannot be told.</summary>
    public static Screen? ScreenUnderPointer(this Window window)
    {
        var screens = window.Screens;
        if (NativePointer.Position() is { } pointer)
        {
            foreach (var screen in screens.All)
            {
                // The pointer is reported in the same units as the screens' own bounds on Windows (pixels) and in
                // points on macOS, where a screen's bounds are its points multiplied by its scale.
                var bounds = OperatingSystem.IsMacOS()
                    ? new Rect(screen.Bounds.X / screen.Scaling, screen.Bounds.Y / screen.Scaling, screen.Bounds.Width / screen.Scaling, screen.Bounds.Height / screen.Scaling)
                    : new Rect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height);
                if (bounds.Contains(pointer)) return screen;
            }
        }
        return screens.Primary ?? screens.All.FirstOrDefault();
    }

    /// <summary>Gives an ordinary window its title, icon, glass and size, and centres it on the screen.</summary>
    public static void Prepare(this Window window, string title, double width, double height, bool resizable = true)
    {
        window.Title = title;
        Glass.Dress(window);
        window.Icon = TrayImages.WindowIcon();
        window.Width = width;
        // The content now runs up under the title bar, so the window is that much taller and the content keeps its room.
        window.Height = height + Glass.TitleBarHeight;
        window.MinWidth = Math.Min(width, 320);
        window.MinHeight = Math.Min(height, 180) + Glass.TitleBarHeight;
        window.CanResize = resizable;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    public static void BringToFront(this Window window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>Reads "#RRGGBB" or "#AARRGGBB". Returns null for anything else, so a bad value falls back to the theme.</summary>
    public static Color? ParseColor(string? value)
    {
        var hex = value?.Trim().TrimStart('#') ?? "";
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var number)) return null;
        var alpha = hex.Length == 8 ? (byte)(number >> 24) : (byte)0xFF;
        return Color.FromArgb(alpha, (byte)(number >> 16), (byte)(number >> 8), (byte)number);
    }

    /// <summary>True for Ctrl+Enter, and for Command+Enter, which is what a Mac user reaches for.</summary>
    public static bool IsSendShortcut(this Avalonia.Input.KeyEventArgs e) =>
        e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return
        && (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta));
}
