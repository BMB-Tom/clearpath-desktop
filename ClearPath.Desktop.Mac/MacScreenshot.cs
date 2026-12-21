using System.Diagnostics;
using ClearPath.Desktop.Core;
using SkiaSharp;

namespace ClearPath.Desktop;

/// <summary>
/// The macOS way of taking the picture Windows takes with GDI: the system's screencapture tool saves one picture per
/// display, and they are joined side by side into the single JPEG the rest of the app expects.
/// </summary>
internal static class MacScreenshot
{
    private const string ScreenCaptureTool = "/usr/sbin/screencapture";

    /// <summary>More displays than this are not worth a wider picture; the first ones are kept.</summary>
    private const int MaxDisplays = 6;

    /// <summary>Captures every display. Returns null when the person has not allowed it, or the screen cannot be read.</summary>
    public static byte[]? Capture()
    {
        if (!MacScreenAccess.IsAllowed())
        {
            // Without permission the picture would show the desktop background and nothing else. Leave it out, and let
            // macOS ask, so the option is there next time.
            Log.Info("Screenshots are not allowed for ClearPath yet (Privacy & Security › Screen & System Audio Recording).");
            MacScreenAccess.Ask();
            return null;
        }

        var folder = Path.Combine(Path.GetTempPath(), $"ClearPath-capture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            // screencapture fills one file per display, in order, and ignores names it has no display for.
            var files = Enumerable.Range(1, MaxDisplays).Select(index => Path.Combine(folder, $"display-{index}.png")).ToList();
            var start = new ProcessStartInfo(ScreenCaptureTool) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "-x", "-t", "png" } };
            foreach (var file in files) start.ArgumentList.Add(file);
            using (var tool = Process.Start(start))
            {
                if (tool is null) return null;
                if (!tool.WaitForExit(15_000))
                {
                    tool.Kill();
                    return null;
                }
            }

            var displays = new List<SKBitmap>();
            try
            {
                foreach (var file in files.Where(File.Exists))
                {
                    if (SKBitmap.Decode(file) is { } display) displays.Add(display);
                }
                if (displays.Count == 0) return null;
                using var whole = Join(displays);
                return EncodeToFit(whole);
            }
            finally
            {
                foreach (var display in displays) display.Dispose();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Left for the system's temp cleanup.
            }
        }
    }

    /// <summary>Puts the displays side by side, tops level, on black.</summary>
    internal static SKBitmap Join(IReadOnlyList<SKBitmap> displays)
    {
        var whole = new SKBitmap(displays.Sum(display => display.Width), displays.Max(display => display.Height), SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(whole);
        canvas.Clear(SKColors.Black);
        var left = 0;
        foreach (var display in displays)
        {
            canvas.DrawBitmap(display, left, 0);
            left += display.Width;
        }
        return whole;
    }

    /// <summary>Lowers the quality first, then the size, until the picture fits; the same steps as the Windows edition.</summary>
    internal static byte[]? EncodeToFit(SKBitmap picture, int maxBytes = ScreenCapture.MaxBytes)
    {
        foreach (var (scale, quality) in ScreenCapture.Attempts)
        {
            var bytes = Encode(picture, scale, quality);
            if (bytes.Length <= maxBytes) return bytes;
        }
        return null;
    }

    private static byte[] Encode(SKBitmap picture, double scale, int quality)
    {
        if (scale >= 1.0)
        {
            using var data = picture.Encode(SKEncodedImageFormat.Jpeg, quality);
            return data.ToArray();
        }
        var size = new SKImageInfo(Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var smaller = picture.Resize(size, new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var encoded = smaller.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }
}
