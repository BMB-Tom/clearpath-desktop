using System.Drawing;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>
/// The Windows screen recorder, fed made-up pictures in place of the screen. The pictures go through Windows' real
/// H.264 encoder, so these need Windows' media features (they are missing from the "N" editions until installed).
/// </summary>
public sealed class ScreenVideoRecorderTests
{
    /// <summary>A grey picture that gets a shade lighter each time, so the encoder has something that changes.</summary>
    private sealed class Pictures(int width, int height, bool broken = false) : IFrameSource
    {
        public int Width => width;
        public int Height => height;
        public int Reads { get; private set; }
        public bool Disposed { get; private set; }

        public void Read(byte[] pixels)
        {
            if (broken) throw new InvalidOperationException("The screen cannot be read.");
            Assert.Equal(width * height * 4, pixels.Length);
            Array.Fill(pixels, (byte)(40 + Reads % 200));
            Reads++;
        }

        public void Dispose() => Disposed = true;
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_recording_is_saved_as_an_MP4_the_portal_will_take()
    {
        var pictures = new Pictures(320, 240);
        var recorder = new ScreenVideoRecorder(() => pictures);
        string? path = null;
        try
        {
            recorder.Start();
            Assert.False(recorder.Ended.IsCompleted);
            await Task.Delay(TimeSpan.FromSeconds(1.2), Cancel);
            path = await recorder.StopAsync(Cancel);

            Assert.NotNull(path);
            Assert.Null(TicketForm.CheckVideo(path));
            Assert.Equal("video/mp4", ScreenRecording.ContentType(path));
            var start = new byte[12];
            using (var file = File.OpenRead(path)) file.ReadExactly(start);
            Assert.Equal("ftyp", System.Text.Encoding.ASCII.GetString(start, 4, 4)); // what the portal looks for
            Assert.True(pictures.Reads >= 3, $"only {pictures.Reads} pictures were taken");
            await recorder.Ended.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
            Assert.True(pictures.Disposed);
            // Stopping twice is harmless.
            Assert.Null(await recorder.StopAsync(Cancel));
        }
        finally
        {
            ScreenRecording.Discard(path);
        }
    }

    [Fact]
    public async Task A_recording_ends_by_itself_at_the_time_limit()
    {
        var recorder = new ScreenVideoRecorder(() => new Pictures(160, 120), maxSeconds: 1);
        recorder.Start();

        await recorder.Ended.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        var path = await recorder.StopAsync(Cancel);
        Assert.NotNull(path);
        ScreenRecording.Discard(path);
    }

    [Fact]
    public async Task A_screen_that_cannot_be_read_is_reported_when_recording_starts()
    {
        var pictures = new Pictures(160, 120, broken: true);
        var recorder = new ScreenVideoRecorder(() => pictures);

        Assert.Throws<InvalidOperationException>(recorder.Start);

        Assert.True(recorder.Ended.IsCompleted);
        Assert.True(pictures.Disposed);
        Assert.Null(await recorder.StopAsync(Cancel));
        recorder.Abandon();
    }

    [Fact]
    public async Task An_abandoned_recording_leaves_no_file_behind()
    {
        var before = Directory.GetFiles(Path.GetTempPath(), "ClearPath-video-*.mp4");
        var recorder = new ScreenVideoRecorder(() => new Pictures(160, 120));
        recorder.Start();
        await Task.Delay(TimeSpan.FromSeconds(0.5), Cancel);

        recorder.Abandon();

        await recorder.Ended.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        // The file goes once the encoder has let go of it.
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (Directory.GetFiles(Path.GetTempPath(), "ClearPath-video-*.mp4").Except(before).Any()) await Task.Delay(250, Cancel);
            else break;
        }
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "ClearPath-video-*.mp4").Except(before));
        Assert.Null(await recorder.StopAsync(Cancel));
    }

    [Theory]
    [InlineData(1920, 1080, 1600, 900)] // scaled down, same shape
    [InlineData(3840, 2160, 1600, 900)]
    [InlineData(1366, 768, 1366, 768)]  // small enough: left alone
    [InlineData(1365, 767, 1364, 766)]  // odd sizes are made even, as H.264 needs
    [InlineData(1080, 1920, 506, 900)]  // a monitor turned on its side
    [InlineData(3440, 1440, 1600, 668)] // ultrawide
    public void The_picture_fits_the_limit_and_keeps_its_shape(int monitorWidth, int monitorHeight, int width, int height)
    {
        Assert.Equal((width, height), ScreenFrames.Fit(new Size(monitorWidth, monitorHeight), ScreenVideoRecorder.LargestPicture));
    }

    [Fact]
    public void The_longest_recording_at_the_target_rate_fits_under_the_upload_limit()
    {
        var expected = (long)ScreenVideoRecorder.BitsPerSecond / 8 * ScreenRecording.MaxSeconds;
        Assert.True(expected < ScreenRecording.MaxBytes * 3 / 4, $"{expected} bytes leaves too little room under {ScreenRecording.MaxBytes}");
    }
}
