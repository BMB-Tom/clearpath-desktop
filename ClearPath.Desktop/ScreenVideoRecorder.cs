using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using ClearPath.Desktop.Core;
using Microsoft.Win32.SafeHandles;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace ClearPath.Desktop;

/// <summary>Where a recording's pictures come from: the screen, or made-up pictures when the encoder is being tested.</summary>
internal interface IFrameSource : IDisposable
{
    int Width { get; }
    int Height { get; }

    /// <summary>Fills a buffer of Width × Height × 4 bytes with the current picture: blue, green, red, unused; top row first.</summary>
    void Read(byte[] pixels);
}

/// <summary>
/// Records the screen as an MP4 for a support ticket. A few pictures a second are taken of the monitor the mouse
/// pointer is on and handed to Windows' own H.264 encoder, so nothing extra has to be installed. The frame rate, size
/// and bit rate are chosen so the longest recording allowed stays under the portal's limit.
/// </summary>
internal sealed class ScreenVideoRecorder : IScreenRecorder
{
    public const int FramesPerSecond = 5;

    /// <summary>About 18 MB for the longest recording, which leaves room under <see cref="ScreenRecording.MaxBytes"/>.</summary>
    public const uint BitsPerSecond = 1_200_000;

    /// <summary>Room left for what the encoder is still holding when the file is found to be nearly full.</summary>
    private const long Headroom = 3 * 1024 * 1024;

    /// <summary>A bigger monitor is scaled down to fit this. Text stays readable and the file stays small.</summary>
    public static readonly Size LargestPicture = new(1600, 900);

    /// <summary>Media Foundation's MF_MT_DEFAULT_STRIDE: the bytes from one row of a picture to the next.</summary>
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    private readonly Func<IFrameSource> open;
    private readonly int maxSeconds;
    // The encoder asks for pictures when it is ready for them. A short queue between the two absorbs a slow moment;
    // if it fills, pictures are skipped rather than piling up in memory.
    private readonly Channel<(byte[] Pixels, TimeSpan Time)> frames =
        Channel.CreateBounded<(byte[] Pixels, TimeSpan Time)>(new BoundedChannelOptions(3) { SingleWriter = true });
    private readonly ConcurrentBag<byte[]> spare = [];
    private readonly CancellationTokenSource stopping = new();
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<bool>? encoding;
    private volatile SafeFileHandle? output;
    private string? path;
    private int width;
    private int height;
    private int delivered;
    private int state; // 0 not started, 1 recording, 2 finished

    public ScreenVideoRecorder() : this(() => new ScreenFrames(LargestPicture))
    {
    }

    internal ScreenVideoRecorder(Func<IFrameSource> open, int maxSeconds = ScreenRecording.MaxSeconds)
    {
        this.open = open;
        this.maxSeconds = maxSeconds;
    }

    public Task Ended => ended.Task;

    public void Start()
    {
        if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return;
        IFrameSource? source = null;
        try
        {
            source = open();
            width = source.Width;
            height = source.Height;
            // Take the first picture here, so a screen that cannot be read is reported to the caller straight away.
            var first = new byte[width * height * 4];
            source.Read(first);
            frames.Writer.TryWrite((first, TimeSpan.Zero));
        }
        catch
        {
            state = 2;
            source?.Dispose();
            ended.TrySetResult();
            throw;
        }

        path = Path.Combine(Path.GetTempPath(), $"ClearPath-video-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
        encoding = Task.Run(EncodeAsync);
        new Thread(() => Capture(source)) { IsBackground = true, Name = "ClearPath screen recording" }.Start();
    }

    public async Task<string?> StopAsync(CancellationToken cancellation = default)
    {
        if (Interlocked.CompareExchange(ref state, 2, 1) != 1) return null;
        stopping.Cancel();
        var file = path;
        try
        {
            if (await encoding!.WaitAsync(cancellation) && file is not null && new FileInfo(file).Length > 0) return file;
        }
        catch (OperationCanceledException)
        {
            DiscardWhenEncoded();
            throw;
        }
        catch (Exception exception)
        {
            Log.Error("Could not save the screen recording", exception);
        }
        ScreenRecording.Discard(file);
        return null;
    }

    public void Abandon()
    {
        if (Interlocked.CompareExchange(ref state, 2, 1) != 1) return;
        stopping.Cancel();
        DiscardWhenEncoded();
    }

    /// <summary>The file is still open until the encoder has finished with it, so it is removed after that.</summary>
    private void DiscardWhenEncoded()
    {
        var file = path;
        _ = encoding?.ContinueWith(_ => ScreenRecording.Discard(file), TaskScheduler.Default);
    }

    private void Capture(IFrameSource source)
    {
        var interval = TimeSpan.FromSeconds(1.0 / FramesPerSecond);
        var limit = TimeSpan.FromSeconds(maxSeconds);
        var clock = Stopwatch.StartNew();
        var next = interval;
        try
        {
            while (clock.Elapsed < limit && !NearlyFull())
            {
                var wait = next - clock.Elapsed;
                if (wait > TimeSpan.Zero ? stopping.Token.WaitHandle.WaitOne(wait) : stopping.IsCancellationRequested) break;
                next = TimeSpan.FromTicks(Math.Max(next.Ticks, clock.Elapsed.Ticks - interval.Ticks)) + interval;

                if (!spare.TryTake(out var pixels)) pixels = new byte[width * height * 4];
                source.Read(pixels);
                if (!frames.Writer.TryWrite((pixels, clock.Elapsed))) spare.Add(pixels);
            }
        }
        catch (Exception exception)
        {
            Log.Error("The screen recording stopped early", exception);
        }
        finally
        {
            // With nothing more to come, the encoder finishes the file.
            frames.Writer.TryComplete();
            source.Dispose();
            ended.TrySetResult();
        }
    }

    /// <summary>
    /// The bit rate is a target the encoder can overshoot when the whole screen keeps changing (a film playing, say),
    /// so the file itself is watched and the recording ended before it is too big to send.
    /// </summary>
    private bool NearlyFull()
    {
        try
        {
            return output is { IsClosed: false } handle && RandomAccess.GetLength(handle) > ScreenRecording.MaxBytes - Headroom;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or IOException)
        {
            return false;
        }
    }

    private async Task<bool> EncodeAsync()
    {
        // The graphics card's encoder is used when it has one; otherwise, or if that fails before any picture has
        // gone in, Windows' own software encoder.
        foreach (var hardware in new[] { true, false })
        {
            try
            {
                using var file = new FileStream(path!, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                using var stream = file.AsRandomAccessStream();
                output = file.SafeFileHandle;
                var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = hardware };
                var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(NewMediaSource(), stream, Profile());
                if (!prepared.CanTranscode)
                {
                    Log.Info($"The screen cannot be encoded {(hardware ? "by the graphics card" : "in software")}: {prepared.FailureReason}");
                    continue;
                }
                await prepared.TranscodeAsync();
                return true;
            }
            catch (Exception exception) when (hardware && Volatile.Read(ref delivered) == 0)
            {
                Log.Error("Encoding on the graphics card failed; trying without it", exception);
            }
        }
        return false;
    }

    private MediaStreamSource NewMediaSource()
    {
        var input = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
        input.FrameRate.Numerator = FramesPerSecond;
        input.FrameRate.Denominator = 1;
        // Says the first row in a buffer is the top of the picture. Without it Windows takes an RGB picture to be
        // stored bottom row first, and the video comes out upside down.
        input.Properties[DefaultStride] = (uint)(width * 4);
        var media = new MediaStreamSource(new VideoStreamDescriptor(input)) { BufferTime = TimeSpan.Zero, CanSeek = false };
        media.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        media.SampleRequested += OnSampleRequested;
        return media;
    }

    private MediaEncodingProfile Profile()
    {
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        profile.Audio = null; // the screen only: nothing in the room is recorded
        profile.Video.Width = (uint)width;
        profile.Video.Height = (uint)height;
        profile.Video.Bitrate = BitsPerSecond;
        profile.Video.FrameRate.Numerator = FramesPerSecond;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = 1;
        profile.Video.PixelAspectRatio.Denominator = 1;
        return profile;
    }

    private async void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs e)
    {
        var deferral = e.Request.GetDeferral();
        try
        {
            // Leaving the sample empty tells the encoder the recording has ended.
            if (await frames.Reader.WaitToReadAsync() && frames.Reader.TryRead(out var frame))
            {
                var sample = MediaStreamSample.CreateFromBuffer(frame.Pixels.AsBuffer(), frame.Time);
                sample.Duration = TimeSpan.FromSeconds(1.0 / FramesPerSecond);
                sample.KeyFrame = true;
                sample.Processed += (_, _) => spare.Add(frame.Pixels);
                e.Request.Sample = sample;
                Interlocked.Increment(ref delivered);
            }
        }
        catch (Exception exception)
        {
            Log.Error("A picture could not be handed to the video encoder", exception);
        }
        finally
        {
            deferral.Complete();
        }
    }
}

/// <summary>Pictures of the monitor the mouse pointer is on when recording starts, with the pointer drawn in.</summary>
internal sealed class ScreenFrames : IFrameSource
{
    private readonly Rectangle bounds;
    private readonly Bitmap full;
    private readonly Graphics onFull;
    private readonly Bitmap? scaled;
    private readonly Graphics? onScaled;

    public ScreenFrames(Size largest)
    {
        bounds = MonitorUnderPointer();
        if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidOperationException("The screen's size could not be read.");
        (Width, Height) = Fit(bounds.Size, largest);
        full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        onFull = Graphics.FromImage(full);
        if (Width == bounds.Width && Height == bounds.Height) return;
        scaled = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        onScaled = Graphics.FromImage(scaled);
        onScaled.InterpolationMode = InterpolationMode.HighQualityBilinear;
        onScaled.PixelOffsetMode = PixelOffsetMode.Half;
        onScaled.CompositingMode = CompositingMode.SourceCopy;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>The picture size for a monitor: never bigger than the limit, the same shape, and even numbers as H.264 needs.</summary>
    public static (int Width, int Height) Fit(Size monitor, Size largest)
    {
        var scale = Math.Min(1.0, Math.Min((double)largest.Width / monitor.Width, (double)largest.Height / monitor.Height));
        return (Math.Max(2, (int)(monitor.Width * scale) & ~1), Math.Max(2, (int)(monitor.Height * scale) & ~1));
    }

    public void Read(byte[] pixels)
    {
        onFull.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        DrawPointer();
        var picture = full;
        if (scaled is not null)
        {
            onScaled!.DrawImage(full, new Rectangle(0, 0, Width, Height));
            picture = scaled;
        }
        var data = picture.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            Marshal.Copy(data.Scan0, pixels, 0, Width * Height * 4);
        }
        finally
        {
            picture.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        onScaled?.Dispose();
        scaled?.Dispose();
        onFull.Dispose();
        full.Dispose();
    }

    /// <summary>A copy of the screen leaves the mouse pointer out, and where it is matters in a support video.</summary>
    private void DrawPointer()
    {
        var pointer = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref pointer) || (pointer.flags & CURSOR_SHOWING) == 0) return;
        if (!GetIconInfo(pointer.hCursor, out var icon)) return;
        try
        {
            var hdc = onFull.GetHdc();
            try
            {
                DrawIconEx(hdc, pointer.ptScreenPos.X - bounds.X - icon.xHotspot, pointer.ptScreenPos.Y - bounds.Y - icon.yHotspot,
                    pointer.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
            }
            finally
            {
                onFull.ReleaseHdc(hdc);
            }
        }
        finally
        {
            if (icon.hbmMask != IntPtr.Zero) DeleteObject(icon.hbmMask);
            if (icon.hbmColor != IntPtr.Zero) DeleteObject(icon.hbmColor);
        }
    }

    private static Rectangle MonitorUnderPointer()
    {
        GetCursorPos(out var pointer);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromPoint(pointer, MONITOR_DEFAULTTONEAREST), ref info)) return Rectangle.Empty;
        return Rectangle.FromLTRB(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
    }

    private const int CURSOR_SHOWING = 1;
    private const int DI_NORMAL = 3;
    private const int MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(IntPtr hdc, int left, int top, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
