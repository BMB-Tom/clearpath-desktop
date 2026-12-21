using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ClearPath.Desktop.Core;

/// <summary>Takes a JPEG picture of every monitor, as Connect2Help did for its "mail with screenshot" items.</summary>
public static class ScreenCapture
{
    /// <summary>Stay under the portal's 5 MB limit with room to spare.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>How a picture that is too big is shrunk: lower the quality first, then the size, until it fits.</summary>
    public static IReadOnlyList<(double Scale, int Quality)> Attempts { get; } = [(1.0, 80), (1.0, 60), (0.75, 60), (0.5, 60), (0.35, 50)];

    /// <summary>
    /// Set by an edition that takes the picture its own way. The macOS app does, because the picture there comes from
    /// the system's screencapture tool and is put together by the app. Windows needs nothing set.
    /// </summary>
    public static Func<byte[]?>? PlatformCapture { get; set; }

    /// <summary>Captures the whole desktop. Returns null if the screen cannot be read (for example on a locked session).</summary>
    public static byte[]? CaptureJpeg()
    {
        try
        {
            if (PlatformCapture is { } capture) return capture();
            return OperatingSystem.IsWindows() ? Windows.Capture() : null;
        }
        catch (Exception exception)
        {
            Log.Error("Screenshot failed", exception);
            return null;
        }
    }

    public static string SaveToTempFile(byte[] jpeg)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ClearPath-screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.jpg");
        File.WriteAllBytes(path, jpeg);
        return path;
    }

    [SupportedOSPlatform("windows")]
    private static class Windows
    {
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        public static byte[]? Capture()
        {
            var bounds = new Rectangle(
                GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(full))
            {
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            }

            foreach (var (scale, quality) in Attempts)
            {
                var bytes = Encode(full, scale, quality);
                if (bytes.Length <= MaxBytes) return bytes;
            }
            return null;
        }

        private static byte[] Encode(Bitmap source, double scale, long quality)
        {
            Bitmap? scaled = null;
            try
            {
                var image = source;
                if (scale < 1.0)
                {
                    scaled = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)), PixelFormat.Format24bppRgb);
                    using var graphics = Graphics.FromImage(scaled);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(source, 0, 0, scaled.Width, scaled.Height);
                    image = scaled;
                }
                var codec = ImageCodecInfo.GetImageEncoders().First(encoder => encoder.FormatID == ImageFormat.Jpeg.Guid);
                using var parameters = new EncoderParameters(1);
                parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                using var stream = new MemoryStream();
                image.Save(stream, codec, parameters);
                return stream.ToArray();
            }
            finally
            {
                scaled?.Dispose();
            }
        }
    }
}
